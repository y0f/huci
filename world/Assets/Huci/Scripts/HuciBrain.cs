using UdonSharp;
using UnityEngine;
using UnityEngine.UI;
using VRC.SDK3.Data;
using VRC.SDKBase;
using VRC.SDK3.Rendering;
using VRC.Udon.Common.Interfaces;

/// Drives the language model. The model itself is the list of shader passes; this
/// script feeds it tokens, a few passes per frame, and reads the reply back.
///
/// Generation stays on the GPU: the shaders feed each picked token back in themselves.
/// The script learns which tokens were picked through an asynchronous readback, a few
/// frames late, which is also how it finds the end of the reply.
///
/// One conversation is shared by everyone in the instance. The player who asks owns the
/// object and generates the reply on their own GPU; the question, the reply text and
/// its tokens are synced. Everyone else shows the text and, with `replay` on, feeds the
/// same tokens through their own copy of the model, so their view of the layers and
/// their context match the asker's.
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class HuciBrain : UdonSharpBehaviour
{
    [Header("Model, filled in by Huci > Build world")]
    public Material[] passes;
    public RenderTexture[] targets;
    [Tooltip("Passes before the ones that score, pick and log the next token.")]
    public int body;
    public RenderTexture log;
    [Tooltip("Any texture: a blit needs a source, the passes read their own inputs.")]
    public Texture blank;
    public int context = 512;
    public TextAsset vocabFile;
    public TextAsset mergesFile;
    [Tooltip("The line of context every conversation starts with, from the export.")]
    public string system = "";

    [Header("Scene")]
    public InputField input;
    public Text status;
    public AudioSource voice;
    public AudioClip blip;
    [Tooltip("The cat's body. It turns to the local player; the head follows by itself.")]
    public Transform cat;
    [Header("Balloons: the answer and the visitor's line")]
    [Tooltip("The paper of each balloon.")]
    public Material balloon;
    public Material caption;
    [Tooltip("The lettering of each: a material, and the texture its letters are written into.")]
    public Material saidLetters;
    public Material heardLetters;
    public Texture2D saidGlyphs;
    public Texture2D heardGlyphs;
    [Tooltip("How far each glyph of the typeface moves the pen on, in ems, from space to ~.")]
    public float[] advances;
    [Tooltip("Widest line of each balloon, in ems.")]
    public float saidWidth = 11;
    public float heardWidth = 9;
    [Tooltip("Line height in ems.")]
    public float leading = 1.1f;
    [Tooltip("For pictures taken in the editor: the time on the balloons' clock. Below zero: the real time.")]
    public float staged = -1;

    [Header("Behaviour")]
    [Tooltip("Seconds of rest after a reply before anyone can ask again.")]
    public float cooldown = 3;
    [Tooltip("Tokens a reply may have.")]
    public int maxTokens = 60;
    [Tooltip("Frame rate the pass budget tries to keep while the model runs.")]
    public float targetFrameRate = 72;
    [Tooltip("Shader passes per frame, lowest and highest. A token takes 185.")]
    public int minPasses = 30;
    public int maxPasses = 400;
    [Tooltip("Feed other players' exchanges through this player's copy of the model too.")]
    public bool replay = true;
    [Tooltip("For testing: lines asked automatically once the vocabulary has loaded, separated by |.")]
    public string autoAsk = "";

    // Synced: the exchange everyone sees.
    [UdonSynced] string sharedQuestion = "";
    [UdonSynced] string sharedAnswer = "";
    [UdonSynced] string sharedAsker = "";
    [UdonSynced] int sharedAskerId = -1;
    [UdonSynced] int[] sharedTokens = new int[0];
    [UdonSynced] int sharedTurn;
    [UdonSynced] bool sharedBusy;

    const int ImStart = 1, ImEnd = 2;
    const int LoadPerFrame = 2500;
    const float SyncEvery = 0.3f;

    string[] vocab;
    string[] merges;
    DataDictionary pieceId, mergeRank;
    int loaded;
    bool ready;

    int[] queue = new int[512];
    int queueLength, queueAt;
    bool replyAfterQueue, generating, tokenActive, waiting, exhausted;
    int position, passAt, passCount, generated, turnStart;
    int logged = -1, nextRead, requested;
    Color32[] pixels;
    int[] spoken = new int[0];
    string answer = "", question = "";

    // Replaying someone else's exchange.
    int seenTurn, replayed;
    bool replayClosed = true;

    string[] autoLines = new string[0];
    int autoAt, framesTaken;
    float askedAt, wokeAt, syncedAt, budget = 110, shown;

    int[] encoded = new int[256];
    int encodedLength;
    string[] parts = new string[128];

    int idPosition, idToken, idMode, idSeed, idLayer, idNow, idAsker;

    // Lettering: a cell per letter, and the lines the text was broken into.
    Color[] saidCells, heardCells;
    int saidInked, heardInked;
    bool evened, mine;
    float restUntil;
    int[] lineFrom = new int[16], lineTo = new int[16];
    float[] lineWidth = new float[16];

    void Start() { Init(); }

    public void Init()
    {
        idPosition = VRCShader.PropertyToID("_UdonHuciPosition");
        idToken = VRCShader.PropertyToID("_UdonHuciToken");
        idMode = VRCShader.PropertyToID("_UdonHuciMode");
        idSeed = VRCShader.PropertyToID("_UdonHuciSeed");
        idLayer = VRCShader.PropertyToID("_UdonHuciLayer");
        idNow = VRCShader.PropertyToID("_UdonNow");
        idAsker = VRCShader.PropertyToID("_UdonHuciAsker");
        vocab = vocabFile.text.Split('\n');
        merges = mergesFile.text.Split('\n');
        pieceId = new DataDictionary();
        mergeRank = new DataDictionary();
        pixels = new Color32[context];
        wokeAt = Time.time;
        Show("Loading the vocabulary...");
    }

    void Update()
    {
        if (!ready) { Load(); return; }
        if (autoAt < autoLines.Length && !IsBusy() && !sharedBusy && Time.time >= restUntil) Ask(autoLines[autoAt++]);
        // VRChat's own keyboard fills the field without the "end edit" event, so the
        // field is checked here: text that is no longer being edited is submitted.
        if (input != null && !input.isFocused && input.text.Length > 0) Say();

        if (IsBusy())
        {
            // Spend as many passes as the frame rate allows.
            float frame = Time.deltaTime * targetFrameRate;
            budget = Mathf.Clamp(frame > 1.1f ? budget * 0.85f : budget + 6, minPasses, maxPasses);
            framesTaken++;
            Step((int)budget);
        }
        // Which layer is being computed, for the sheets around Huci. Six passes a layer.
        VRCShader.SetGlobalFloat(idLayer, Layer());
        // The balloons' clock, and where the one who asked stands, for the tail of their line.
        VRCShader.SetGlobalFloat(idNow, Time.timeSinceLevelLoad);
        VRCPlayerApi asker = sharedAskerId >= 0 ? VRCPlayerApi.GetPlayerById(sharedAskerId) : null;
        Vector4 askerAt = Vector4.zero;
        if (asker != null && asker.IsValid())
        {
            askerAt = asker.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position;
            askerAt.w = 1;
        }
        VRCShader.SetGlobalVector(idAsker, askerAt);
        VRCPlayerApi me = Networking.LocalPlayer;
        if (me != null) Face(me.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position);
        float target = question.Length > 0 ? 1 : 0;
        if (shown != target)
        {
            shown = Mathf.MoveTowards(shown, target, Time.deltaTime * 4);
            if (balloon != null) balloon.SetFloat("_Show", shown);
            if (caption != null) caption.SetFloat("_Show", shown);
            if (saidLetters != null) saidLetters.SetFloat("_Show", shown);
            if (heardLetters != null) heardLetters.SetFloat("_Show", shown);
        }

        if (generating && !waiting)
        {
            if (logged >= nextRead)
            {
                // Only the tokens logged before this request are in the data that comes back.
                waiting = true;
                requested = logged;
                VRCAsyncGPUReadback.Request(log, 0, TextureFormat.RGBA32, (IUdonEventReceiver)this);
            }
            else Settle();
        }
        if (generating && Time.time - syncedAt > SyncEvery) Share();
    }

    /// Reads the vocabulary and merge rules into lookup tables, a slice per frame.
    public void Load()
    {
        int total = vocab.Length + merges.Length;
        for (int n = 0; n < LoadPerFrame && loaded < total; n++, loaded++)
        {
            if (loaded < vocab.Length) { if (vocab[loaded].Length > 0) pieceId.SetValue(vocab[loaded], loaded); }
            else { int m = loaded - vocab.Length; if (merges[m].Length > 0) mergeRank.SetValue(merges[m], m); }
        }
        if (loaded < total) return;
        ready = true;
        if (autoAsk.Length > 0) autoLines = autoAsk.Split('|');
        Debug.Log("[Huci] vocabulary loaded after " + (Time.time - wokeAt).ToString("0.0") + " s");
        Show(sharedBusy ? sharedAsker + " is asking..." : "Say something to Huci.");
        // A late joiner starts with the exchange that is already in the balloons.
        if (sharedTurn != seenTurn) OnDeserialization();
    }

    /// Turns Huci to someone whose eyes are at `eye`, at a cat's pace. Its head follows by
    /// itself and the balloons face the viewer in their shader.
    public void Face(Vector3 eye)
    {
        if (cat == null) return;
        Vector3 to = eye - cat.position;
        to.y = 0;
        if (to.sqrMagnitude > 0.04f)
            cat.rotation = Quaternion.RotateTowards(cat.rotation, Quaternion.LookRotation(to), 120 * Time.deltaTime);
    }

    public bool IsReady() { return ready; }
    public bool IsBusy() { return generating || tokenActive || queueAt < queueLength; }
    public string Answer() { return answer; }
    public string Asked() { return question; }
    public bool Replying() { return generating; }
    /// The layer being computed, for the sheets: six passes a layer.
    public float Layer() { return tokenActive ? (passAt - 1) / 6f : -10f; }
    /// Starts a new conversation with the next line.
    public void Forget() { position = 0; logged = -1; }
    public int Logged() { return logged; }

    /// Called by the Send button, and when text is left in the field.
    public void Say()
    {
        if (input == null) return;
        string text = input.text;
        input.text = "";
        Ask(text);
    }

    // Preset questions, for players who would rather not type.
    public void Preset0() { Ask("who are you?"); }
    public void Preset1() { Ask("what do you do all day?"); }
    public void Preset2() { Ask("tell me a joke"); }
    public void Preset3() { Ask("can you see me?"); }

    /// Starts an exchange with a line from the local player.
    public void Ask(string text)
    {
        if (!ready) return;
        if (IsBusy() || sharedBusy)
        {
            Show(sharedBusy && sharedAsker.Length > 0 ? "Wait: " + sharedAsker + " is asking." : "Wait: Huci is thinking.");
            return;
        }
        // One cat for the room: after a reply there is a short rest before the next question.
        if (Time.time < restUntil) { Show("Huci is stretching. Ask again in a moment."); return; }
        text = Clean(text);
        if (text.Length == 0) { Show("English letters only, please."); return; }

        VRCPlayerApi me = Networking.LocalPlayer;
        if (me != null && !Networking.IsOwner(gameObject)) Networking.SetOwner(me, gameObject);
        sharedQuestion = text;
        sharedAnswer = "";
        sharedAsker = me != null ? me.displayName : "";
        sharedAskerId = me != null ? me.playerId : -1;
        sharedTokens = new int[0];
        sharedTurn++;
        sharedBusy = true;
        mine = true;
        seenTurn = sharedTurn;
        replayClosed = true;
        spoken = new int[0];
        Begin(text);
        replyAfterQueue = true;
        generated = 0;
        Share();
        Show("Huci is thinking...");
    }

    /// Queues a user line and the start of a reply, in a fresh context if this one is full.
    void Begin(string text)
    {
        question = text;
        answer = "";
        if (heardGlyphs != null)
        {
            Letter("", heardGlyphs, HeardCells(), heardLetters, caption, heardWidth, heardInked, false);
            heardInked = Letter(text, heardGlyphs, HeardCells(), heardLetters, caption, heardWidth, 0, true);
        }
        if (saidGlyphs != null) saidInked = Letter("", saidGlyphs, SaidCells(), saidLetters, balloon, saidWidth, saidInked, false);
        evened = false;
        askedAt = Time.time;
        framesTaken = 0;
        exhausted = false;
        Fill(text, position == 0);
        // Out of context, or the render textures were lost: start a new conversation.
        // Nothing logged before this point may be read again.
        if (position + queueLength + maxTokens + 4 > context || !log.IsCreated())
        {
            position = 0;
            logged = -1;
            Fill(text, true);
        }
        turnStart = position;
    }

    /// Fills the queue with a user turn and the start of the reply, after the system
    /// line when the context is new.
    void Fill(string text, bool fresh)
    {
        queueLength = 0;
        queueAt = 0;
        if (fresh && system.Length > 0)
        {
            Push(ImStart);
            PushText("system\n" + system);
            Push(ImEnd);
            PushText("\n");
        }
        Push(ImStart);
        PushText("user\n" + text);
        Push(ImEnd);
        PushText("\n");
        Push(ImStart);
        PushText("assistant\n");
    }

    /// Runs up to `count` shader passes, moving on to the next token when one is done.
    public void Step(int count)
    {
        while (count > 0)
        {
            if (!tokenActive && !Next()) return;
            while (passAt < passCount && count > 0)
            {
                VRCGraphics.Blit(blank, targets[passAt], passes[passAt]);
                passAt++;
                count--;
            }
            if (passAt < passCount) return;
            tokenActive = false;
            if (passCount > body) logged = position;
            position++;
        }
    }

    /// Sets up the next token: from the queue while there is one, then whatever the
    /// model picked itself.
    bool Next()
    {
        bool fromQueue = queueAt < queueLength;
        if (!fromQueue && !generating) return false;
        if (!fromQueue && (generated >= maxTokens || position >= context - 1))
        {
            exhausted = true; // the reply hit its length limit without an end token
            return false;
        }
        bool tail = true;
        if (fromQueue)
        {
            VRCShader.SetGlobalFloat(idToken, queue[queueAt]);
            queueAt++;
            tail = replyAfterQueue && queueAt == queueLength;
            if (tail)
            {
                generating = true;
                nextRead = position;
            }
        }
        else generated++;
        VRCShader.SetGlobalFloat(idMode, fromQueue ? 0 : 1);
        VRCShader.SetGlobalFloat(idPosition, position);
        VRCShader.SetGlobalFloat(idSeed, Random.Range(0f, 1000f));
        passAt = 0;
        passCount = tail ? passes.Length : body;
        tokenActive = true;
        return true;
    }

    public override void OnAsyncGpuReadbackComplete(VRCAsyncGPUReadbackRequest request)
    {
        waiting = false;
        if (request.hasError || !request.TryGetData(pixels, 0)) return;
        Heard(pixels, requested);
    }

    /// Takes the tokens picked so far. Pixel i holds the token picked after position i.
    public void Heard(Color32[] picked, int upTo)
    {
        while (generating && nextRead <= upTo)
        {
            int token = picked[nextRead].r + picked[nextRead].g * 256;
            bool done = token <= ImEnd;
            if (!done)
            {
                answer += Text(token);
                int[] longer = new int[spoken.Length + 1];
                spoken.CopyTo(longer, 0);
                longer[spoken.Length] = token;
                spoken = longer;
                Spoke();
            }
            nextRead++;
            if (done) Finish(nextRead);
        }
    }

    /// Ends the reply when it hit its length limit and every token of it has been read.
    public void Settle()
    {
        if (generating && exhausted && logged < nextRead) Finish(logged + 1);
    }

    /// Ends the reply at `at`. The model may have run a little past it, which is undone
    /// by moving the position back.
    void Finish(int at)
    {
        generating = false;
        tokenActive = false;
        exhausted = false;
        position = at;
        Close();
        EvenOut();
        restUntil = Time.time + cooldown;
        mine = false;
        sharedBusy = false;
        Share();
        Show("Say something to Huci.");
        float took = Time.time - askedAt;
        Debug.Log("[Huci] > " + question + " | " + answer + " | " + spoken.Length + " tokens in " + took.ToString("0.0") + " s, " + (framesTaken / Mathf.Max(took, 0.01f)).ToString("0") + " frames per second");
    }

    /// Queues the end of the assistant turn.
    void Close()
    {
        queueLength = 0;
        queueAt = 0;
        Push(ImEnd);
        PushText("\n");
        replyAfterQueue = false;
    }

    Color[] SaidCells()
    {
        if (saidCells == null) saidCells = Blank(saidGlyphs.width * 2);
        return saidCells;
    }
    Color[] HeardCells()
    {
        if (heardCells == null) heardCells = Blank(heardGlyphs.width * 2);
        return heardCells;
    }

    Color[] Blank(int length)
    {
        Color[] cells = new Color[length];
        Color none = new Color(0, 0, -1, 0);
        for (int i = 0; i < length; i++) cells[i] = none;
        return cells;
    }

    /// Balloons are lettered in capitals, as comics are.
    int Glyph(char c)
    {
        int glyph = c >= 'a' && c <= 'z' ? c - 64 : c - 32;
        return glyph < 0 || glyph > 94 ? 31 : glyph;
    }

    float Advance(char c)
    {
        return advances[Glyph(c)];
    }

    /// Breaks the first `count` letters into lines no wider than `width` ems, at spaces.
    /// Fills lineFrom, lineTo and lineWidth and returns the number of lines.
    int Wrap(string text, int count, float width)
    {
        int lines = 0, from = 0, space = -1;
        float x = 0, atSpace = 0;
        for (int i = 0; i < count; i++)
        {
            char c = text[i];
            float advance = Advance(c);
            if (c == ' ') { space = i; atSpace = x; }
            else if (x + advance > width && space <= from && i > from && lines < 14)
            {
                // A word wider than the line is broken where the line ends.
                lineFrom[lines] = from;
                lineTo[lines] = i;
                lineWidth[lines] = x;
                lines++;
                from = i;
                x = 0;
            }
            else if (x + advance > width && space > from && lines < 14)
            {
                lineFrom[lines] = from;
                lineTo[lines] = space;
                lineWidth[lines] = atSpace;
                lines++;
                from = space + 1;
                x -= atSpace + advances[0];
                space = -1;
            }
            x += advance;
        }
        lineFrom[lines] = from;
        lineTo[lines] = count;
        lineWidth[lines] = x;
        return lines + 1;
    }

    /// Breaks the text into `wanted` lines shaped like a lens, the middle lines widest, so
    /// the block sits in an oval. Each line ends at the space nearest to where its share of
    /// the text ends; a break after a full stop or comma is preferred, and one that leaves
    /// a word of a letter or two hanging at the end of a line is avoided.
    int Even(string text, int count, int wanted)
    {
        float total = 0, shares = 0, target = 0, startX = 0;
        for (int i = 0; i < count; i++) total += Advance(text[i]);
        for (int l = 0; l < wanted; l++) shares += Lens(l, wanted);
        int lines = 0, from = 0;
        for (int l = 0; l + 1 < wanted; l++)
        {
            target += total * Lens(l, wanted) / shares;
            float x = startX, bestCost = 1000000, bestX = 0;
            int best = -1;
            for (int i = from; i < count && x < target + 6; i++)
            {
                char c = text[i];
                if (c == ' ' && i > from)
                {
                    char before = text[i - 1];
                    bool mark = before == '.' || before == ',' || before == '!' || before == '?';
                    int word = i - 1;
                    while (word > from && text[word - 1] != ' ') word--;
                    float cost = Mathf.Abs(x - target) - (mark ? 1.2f : 0) + (!mark && i - word <= 2 ? 1.5f : 0);
                    if (cost < bestCost) { bestCost = cost; best = i; bestX = x; }
                }
                x += Advance(c);
            }
            if (best < 0) break;
            lineFrom[lines] = from;
            lineTo[lines] = best;
            lineWidth[lines] = bestX - startX;
            lines++;
            from = best + 1;
            startX = bestX + advances[0];
        }
        lineFrom[lines] = from;
        lineTo[lines] = count;
        lineWidth[lines] = total - startX;
        return lines + 1;
    }

    float Lens(int line, int lines)
    {
        float y = Mathf.Clamp((line + 0.5f) / lines * 2 - 1, -1, 1);
        return Mathf.Sqrt(1 - 0.6f * y * y);
    }

    /// Letters a balloon. Writes into `glyphs`, for every letter, where it stands, which
    /// glyph it is and when it was written; the lettering shader reads that. Letters after
    /// `inked` are new and are written in.
    ///
    /// While Huci is talking the lines are set from the left and only grow, so no letter
    /// that is already there moves under the reader's eye. With `balance`, once Huci is
    /// done, the lines are broken again into a centred lens that fits an oval, and the
    /// second row of the texture holds those places: the letters glide there.
    /// Returns how many letters are inked now.
    int Letter(string text, Texture2D glyphs, Color[] cells, Material letters, Material paper, float width, int inked, bool balance)
    {
        int slots = cells.Length / 2, count = Mathf.Min(text.Length, slots);
        int lines = Wrap(text, count, width);
        if (balance)
        {
            // As many lines as make a block about as tall as a balloon wants.
            float total = lineWidth[lines - 1];
            for (int l = 0; l + 1 < lines; l++) total += lineWidth[l] + advances[0];
            lines = Even(text, count, total < 8 ? 1 : total < 17 ? 2 : total < 28 ? 3 : total < 42 ? 4 : 5);
        }
        float widest = 0, now = staged >= 0 ? staged : Time.timeSinceLevelLoad;
        for (int l = 0; l < lines; l++) widest = Mathf.Max(widest, lineWidth[l]);
        Color none = new Color(0, 0, -1, 0);
        for (int i = count; i < inked; i++) cells[i] = none;
        for (int l = 0; l < lines; l++)
        {
            float x = -widest / 2, y = ((lines - 1) / 2f - l) * leading;
            if (balance && lineTo[l] > lineFrom[l])
            {
                // Centred by its letters: a full stop or comma at the end hangs outside.
                char last = text[lineTo[l] - 1];
                bool mark = last == '.' || last == ',' || last == '!' || last == '?';
                x = -lineWidth[l] / 2 + (mark ? Advance(last) * 0.4f : 0);
            }
            for (int i = lineFrom[l]; i < lineTo[l]; i++)
            {
                char c = text[i];
                float advance = Advance(c);
                Color to = new Color(x + advance / 2, y, c == ' ' ? -1 : Glyph(c), i >= inked ? now : cells[i].a);
                // A letter that was already there keeps its place in the first row and glides.
                if (!balance || i >= inked) cells[i] = to;
                cells[slots + i] = to;
                x += advance;
            }
            if (lineTo[l] < count) { cells[lineTo[l]] = none; cells[slots + lineTo[l]] = none; } // the space the line broke at
        }
        glyphs.SetPixels(cells);
        glyphs.Apply(false);
        Vector4 block = new Vector4(widest, lines, 0, 0);
        bool glide = balance && inked > 0;
        if (!glide)
        {
            letters.SetVector("_Block", block);
            paper.SetVector("_Block", block);
        }
        letters.SetVector("_BlockTo", block);
        paper.SetVector("_BlockTo", block);
        if (balance || inked == 0)
        {
            // Streaming reads the first row (settling far in the future); evened lines the second.
            float since = !balance ? 1000000 : glide ? now : -1000;
            letters.SetFloat("_Settled", since);
            paper.SetFloat("_Settled", since);
        }
        return count;
    }

    /// Huci is done: the lines of its answer are evened out.
    void EvenOut()
    {
        if (evened) return;
        evened = true;
        if (saidGlyphs != null) saidInked = Letter(answer, saidGlyphs, SaidCells(), saidLetters, balloon, saidWidth, saidInked, true);
    }

    void Spoke()
    {
        if (saidGlyphs != null) saidInked = Letter(answer, saidGlyphs, SaidCells(), saidLetters, balloon, saidWidth, saidInked, false);
        if (voice != null && blip != null)
        {
            voice.pitch = Random.Range(0.85f, 1.35f);
            voice.PlayOneShot(blip);
        }
    }

    void Show(string text)
    {
        if (status != null) status.text = text;
    }

    // ---- Sharing ----

    /// Sends the exchange as it stands to the other players. Only the asker does this.
    void Share()
    {
        if (Networking.LocalPlayer == null || !Networking.IsOwner(gameObject)) return;
        sharedAnswer = answer;
        sharedTokens = spoken;
        syncedAt = Time.time;
        RequestSerialization();
    }

    /// Another player's exchange arrived or moved on: show it, and replay its tokens.
    public override void OnDeserialization()
    {
        if (!ready) return;
        // Two players who ask in the same moment reach the same turn number; the one whose
        // exchange is not the synced one has lost the race.
        VRCPlayerApi me = Networking.LocalPlayer;
        bool lost = mine && me != null && sharedAskerId != me.playerId;
        if (sharedTurn != seenTurn || lost)
        {
            // Someone else asked. If this player was generating at the same moment, their
            // exchange is dropped and the context goes back to where it started.
            mine = false;
            if (generating || tokenActive)
            {
                generating = false;
                tokenActive = false;
                position = turnStart;
            }
            seenTurn = sharedTurn;
            replayed = 0;
            replayClosed = !replay;
            Begin(sharedQuestion);
            replyAfterQueue = false;
            if (!replay) { queueLength = 0; queueAt = 0; }
        }
        bool more = answer != sharedAnswer;
        answer = sharedAnswer;
        if (more) Spoke();
        if (!sharedBusy && !evened) { EvenOut(); restUntil = Time.time + cooldown; }
        Show(sharedBusy ? sharedAsker + " is asking..." : "Say something to Huci.");
        if (replayClosed) return;
        if (queueAt == queueLength) { queueLength = 0; queueAt = 0; }
        while (replayed < sharedTokens.Length) Push(sharedTokens[replayed++]);
        if (!sharedBusy)
        {
            Push(ImEnd);
            PushText("\n");
            replayClosed = true;
        }
    }

    /// The asker left in the middle of a reply: whoever owns the cat now ends the exchange,
    /// or nobody could ask again.
    public override void OnPlayerLeft(VRCPlayerApi player)
    {
        if (player == null || player.playerId != sharedAskerId) return;
        SendCustomEventDelayedSeconds(nameof(Release), 1); // after ownership has moved
    }

    public void Release()
    {
        if (!sharedBusy || mine || !Networking.IsOwner(gameObject)) return;
        sharedBusy = false;
        RequestSerialization();
        OnDeserialization();
    }

    // ---- Tokenizer: byte-level BPE, the same vocabulary the model was trained with ----

    string Clean(string text)
    {
        string kept = "";
        for (int i = 0; i < text.Length && kept.Length < 80; i++)
        {
            char c = text[i];
            if (c >= ' ' && c <= '~') kept += c;
        }
        return kept.Trim();
    }

    string Text(int token)
    {
        if (token < 0 || token >= vocab.Length) return "";
        return vocab[token].Replace('\u0120', ' ').Replace('\u010a', '\n');
    }

    void Push(int id)
    {
        if (queueLength < queue.Length) queue[queueLength++] = id;
    }

    void PushText(string text)
    {
        Encode(text);
        for (int i = 0; i < encodedLength; i++) Push(encoded[i]);
    }

    public int EncodedLength() { return encodedLength; }
    public int Encoded(int i) { return encoded[i]; }

    static bool Letter(char c) { return (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'); }
    static bool Digit(char c) { return c >= '0' && c <= '9'; }
    static bool Space(char c) { return c == ' ' || c == '\n' || c == '\t' || c == '\r'; }

    /// Splits text into words the way the model's tokenizer does, then into tokens.
    /// The result is in `encoded`, `encodedLength` long.
    public void Encode(string text)
    {
        encodedLength = 0;
        int n = text.Length, i = 0;
        while (i < n)
        {
            char c = text[i];
            int start = i;
            if (Digit(c)) { i++; }
            else if (Space(c))
            {
                while (i < n && Space(text[i])) i++;
                // A space before a word belongs to that word; the rest is its own token.
                bool wordFollows = i < n && !Digit(text[i]);
                if (wordFollows)
                {
                    if (i - start > 1) Word(text.Substring(start, i - start - 1));
                    if (text[i - 1] != ' ') { Word(text.Substring(i - 1, 1)); continue; }
                    start = i - 1;
                    i = WordEnd(text, i);
                }
            }
            else i = WordEnd(text, i);
            Word(text.Substring(start, i - start));
        }
    }

    /// Where the word starting at `i` ends: a contraction, a run of letters or a run of symbols.
    int WordEnd(string text, int i)
    {
        int n = text.Length;
        char c = text[i];
        if (c == '\'' && i + 1 < n)
        {
            char a = text[i + 1];
            char b = i + 2 < n ? text[i + 2] : ' ';
            if ((a == 'r' && b == 'e') || (a == 'v' && b == 'e') || (a == 'l' && b == 'l')) return i + 3;
            if (a == 's' || a == 't' || a == 'm' || a == 'd') return i + 2;
        }
        if (Letter(c))
        {
            while (i < n && Letter(text[i])) i++;
            return i;
        }
        while (i < n && !Letter(text[i]) && !Digit(text[i]) && !Space(text[i])) i++;
        return i;
    }

    /// Merges the characters of one word into tokens, lowest-ranked pair first.
    void Word(string word)
    {
        int count = word.Length;
        if (count == 0) return;
        if (count > parts.Length) count = parts.Length;
        for (int i = 0; i < count; i++)
        {
            char c = word[i];
            parts[i] = c == ' ' ? "\u0120" : c == '\n' ? "\u010a" : c.ToString();
        }
        DataToken found;
        while (count > 1)
        {
            int best = 1000000, at = -1;
            for (int i = 0; i < count - 1; i++)
            {
                if (mergeRank.TryGetValue(parts[i] + " " + parts[i + 1], TokenType.Int, out found) && found.Int < best)
                {
                    best = found.Int;
                    at = i;
                }
            }
            if (at < 0) break;
            string a = parts[at], b = parts[at + 1];
            int j = 0;
            for (int i = 0; i < count; i++)
            {
                if (i < count - 1 && parts[i] == a && parts[i + 1] == b) { parts[j++] = a + b; i++; }
                else parts[j++] = parts[i];
            }
            count = j;
        }
        for (int i = 0; i < count && encodedLength < encoded.Length; i++)
        {
            encoded[encodedLength++] = pieceId.TryGetValue(parts[i], TokenType.Int, out found) ? found.Int : 0;
        }
    }
}
