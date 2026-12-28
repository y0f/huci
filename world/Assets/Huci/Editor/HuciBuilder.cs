using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Core;
using VRC.Editor;
using VRC.SDKBase.Editor;

/// Turns the exported model (../web/model) into Unity assets: one texture per weight
/// matrix, the render textures the passes write to, and one material per pass, in the
/// order a word piece runs through them.
public static class HuciBuilder
{
    public const string Generated = "Assets/Huci/Generated";
    const int LogitsWidth = 256;

    public class Plan
    {
        public Dictionary<string, int> config = new Dictionary<string, int>();
        public int[] checkIds, checkTop;
        public string system = "";
        public float[] checkValues;
        // One entry per pass. The body is every pass up to the last layer; the tail
        // scores the next piece, picks one and logs it.
        public List<Material> passes = new List<Material>();
        public List<RenderTexture> targets = new List<RenderTexture>();
        public int body;
        public RenderTexture logits, picked, log, x;
        public Texture2D blank;
        public RenderTexture[] stores;
    }

    static string ModelDir => Path.GetFullPath(Path.Combine(Application.dataPath, "../../web/model"));

    [MenuItem("Huci/Build model assets")]
    public static Plan Build()
    {
        var plan = new Plan();
        var tensors = new List<(string name, int rows, int cols, long offset)>();
        string[] parts = null;
        long bytes = 0;
        foreach (var line in File.ReadAllLines(Path.Combine(ModelDir, "model.txt")))
        {
            var f = line.Split(' ');
            if (f[0] == "config") foreach (var pair in f.Skip(1)) plan.config[pair.Split('=')[0]] = int.Parse(pair.Split('=')[1]);
            else if (f[0] == "system") plan.system = line.Substring(7);
            else if (f[0] == "bytes") bytes = long.Parse(f[1]);
            else if (f[0] == "parts") parts = f.Skip(1).ToArray();
            else if (f[0] == "check_ids") plan.checkIds = f.Skip(1).Select(int.Parse).ToArray();
            else if (f[0] == "check_top") plan.checkTop = f.Skip(1).Select(int.Parse).ToArray();
            else if (f[0] == "check_values") plan.checkValues = f.Skip(1).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            else if (f[0] == "tensor") tensors.Add((f[1], int.Parse(f[2]), int.Parse(f[3]), long.Parse(f[4])));
        }
        int dim = plan.config["dim"], layers = plan.config["layers"], heads = plan.config["heads"], kvHeads = plan.config["kvHeads"];
        int hidden = plan.config["hidden"], vocab = plan.config["vocab"], ctx = plan.config["ctx"], theta = plan.config["theta"];
        // Sizes in texels: four values each.
        int head = dim / heads, dim4 = dim / 4, hidden4 = hidden / 4, head4 = head / 4, group = heads / kvHeads;
        int keys = dim4, values = (dim + kvHeads * head) / 4, row = (dim + 2 * kvHeads * head) / 4, perRow = 8192 / dim4;

        // The weight textures are kept between builds while the export is the same one.
        string stamp = File.GetLastWriteTimeUtc(Path.Combine(ModelDir, "model.txt")).Ticks + " " + bytes;
        string stampFile = Path.Combine(Application.dataPath, "Huci/Generated/Weights/export.txt");
        bool keep = File.Exists(stampFile) && File.ReadAllText(stampFile) == stamp;
        var all = new byte[bytes];
        long read = 0;
        foreach (var part in parts.Where(_ => !keep))
        {
            var chunk = File.ReadAllBytes(Path.Combine(ModelDir, part));
            Buffer.BlockCopy(chunk, 0, all, (int)read, chunk.Length);
            read += chunk.Length;
        }
        if (read != 0 && read != bytes) throw new Exception("The weight files are incomplete.");

        // Binary assets: the weights would be twice the size as text. Put back at the end.
        var serialization = EditorSettings.serializationMode;
        EditorSettings.serializationMode = SerializationMode.Mixed;
        if (!keep && AssetDatabase.IsValidFolder(Generated)) AssetDatabase.DeleteAsset(Generated);
        if (!AssetDatabase.IsValidFolder(Generated)) AssetDatabase.CreateFolder("Assets/Huci", "Generated");
        foreach (var sub in new[] { "Targets", "Passes" })
        {
            if (AssetDatabase.IsValidFolder($"{Generated}/{sub}")) AssetDatabase.DeleteAsset($"{Generated}/{sub}");
            AssetDatabase.CreateFolder(Generated, sub);
        }
        if (!keep) AssetDatabase.CreateFolder(Generated, "Weights");

        var w = new Dictionary<string, Texture2D>();
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var t in tensors)
            {
                if (keep)
                {
                    w[t.name] = AssetDatabase.LoadAssetAtPath<Texture2D>($"{Generated}/Weights/{t.name}.asset");
                    continue;
                }
                int width = t.cols / 4, height = t.rows;
                if (t.name == "embed") { width = perRow * dim4; height = (vocab + perRow - 1) / perRow; }
                var data = new byte[width * height * 8];
                Buffer.BlockCopy(all, (int)(t.offset * 2), data, 0, t.rows * t.cols * 2);
                var texture = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                texture.LoadRawTextureData(data);
                texture.Apply(false, false);
                AssetDatabase.CreateAsset(texture, $"{Generated}/Weights/{t.name}.asset");
                w[t.name] = texture;
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        File.WriteAllText(stampFile, stamp);

        RenderTexture Target(string name, int width, int height, RenderTextureFormat format = RenderTextureFormat.ARGBFloat)
        {
            var rt = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, useMipMap = false, autoGenerateMips = false };
            AssetDatabase.CreateAsset(rt, $"{Generated}/Targets/{name}.renderTexture");
            return rt;
        }
        RenderTexture x = Target("x", dim4, 1), y = Target("y", dim4, 1), normed = Target("normed", dim4, 1), mixed = Target("mixed", dim4, 1);
        RenderTexture gated = Target("hidden", hidden4, 1), scores = Target("scores", ctx, heads, RenderTextureFormat.RFloat);
        plan.logits = Target("logits", LogitsWidth, vocab / LogitsWidth, RenderTextureFormat.RFloat);
        plan.picked = Target("picked", 1, 1, RenderTextureFormat.RFloat);
        plan.log = Target("log", ctx, 1, RenderTextureFormat.ARGB32);
        plan.x = x;
        plan.stores = new RenderTexture[layers];

        void Pass(string name, string shader, RenderTexture target, params (string key, object value)[] set)
        {
            var material = new Material(Shader.Find("Huci/" + shader));
            foreach (var (key, value) in set)
            {
                if (value is Texture texture) material.SetTexture(key, texture);
                else material.SetFloat(key, Convert.ToSingle(value));
            }
            AssetDatabase.CreateAsset(material, $"{Generated}/Passes/{plan.passes.Count:000} {name}.mat");
            plan.passes.Add(material);
            plan.targets.Add(target);
        }

        Pass("embed", "Embed", x, ("_Tok", w["embed"]), ("_Picked", plan.picked), ("_PerRow", perRow), ("_Width", dim4));
        for (int l = 0; l < layers; l++)
        {
            // [query | key | value] for every position so far, one row each.
            var store = plan.stores[l] = Target($"store {l:00}", row, ctx);
            string p = l + ".";
            Pass(p + "qkv", "Linear", store, ("_W", w[p + "qkv"]), ("_X", x), ("_N", dim4), ("_Norm", 1), ("_Store", 1));
            Pass(p + "scores", "Scores", scores, ("_KV", store), ("_Half4", head4 / 2), ("_Group", group), ("_Keys", keys), ("_Theta", theta));
            Pass(p + "mix", "Mix", mixed, ("_S", scores), ("_KV", store), ("_Head4", head4), ("_Group", group), ("_Values", values));
            Pass(p + "out", "Linear", y, ("_W", w[p + "o"]), ("_X", mixed), ("_Add", x), ("_N", dim4), ("_Mode", 1));
            Pass(p + "gated", "Gated", gated, ("_Gate", w[p + "gate"]), ("_Up", w[p + "up"]), ("_X", y), ("_N", dim4));
            Pass(p + "down", "Linear", x, ("_W", w[p + "down"]), ("_X", gated), ("_Add", y), ("_N", hidden4), ("_Mode", 1));
        }
        plan.body = plan.passes.Count;
        Pass("final norm", "Norm", normed, ("_X", x), ("_G", w["final"]), ("_N", dim4));
        Pass("logits", "Logits", plan.logits, ("_Tok", w["embed"]), ("_X", normed), ("_PerRow", perRow), ("_Width", dim4), ("_Across", LogitsWidth));
        Pass("pick", "Pick", plan.picked, ("_Logits", plan.logits), ("_Width", LogitsWidth), ("_Height", vocab / LogitsWidth), ("_Temperature", 0.3f));
        Pass("log", "Log", plan.log, ("_Picked", plan.picked));
        plan.blank = new Texture2D(1, 1, TextureFormat.RGBA32, false, true);
        AssetDatabase.CreateAsset(plan.blank, $"{Generated}/blank.asset");
        AssetDatabase.SaveAssets();
        EditorSettings.serializationMode = serialization;
        Debug.Log($"HUCI built {tensors.Count} weight textures, {plan.passes.Count} passes");
        return plan;
    }

    static float[] Read(RenderTexture rt)
    {
        var texture = new Texture2D(rt.width, rt.height, TextureFormat.RGBAFloat, false, true);
        RenderTexture.active = rt;
        texture.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        RenderTexture.active = null;
        return texture.GetPixels().Select(c => c.r).ToArray();
    }

    static void Test(Plan plan)
    {
        int last = plan.checkIds.Length - 1;
        plan.passes[plan.passes.Count - 2].SetFloat("_Temperature", 0);
        for (int i = 0; i <= last; i++)
        {
            Shader.SetGlobalFloat("_UdonHuciPosition", i);
            Shader.SetGlobalFloat("_UdonHuciToken", plan.checkIds[i]);
            Shader.SetGlobalFloat("_UdonHuciMode", 0);
            Shader.SetGlobalFloat("_UdonHuciSeed", 1);
            int count = i == last ? plan.passes.Count : plan.body;
            for (int p = 0; p < count; p++) Graphics.Blit(null, plan.targets[p], plan.passes[p]);
        }
        plan.passes[plan.passes.Count - 2].SetFloat("_Temperature", 0.3f);

        var scores = Read(plan.logits);
        var top = scores.OrderByDescending(v => v).Take(plan.checkValues.Length).ToArray();
        float difference = top.Select((v, i) => Mathf.Abs(v - plan.checkValues[i])).Max();
        int picked = Mathf.RoundToInt(Read(plan.picked)[0]);
        Debug.Log($"HUCI SELFTEST difference={difference:0.00000} top={top[0]:0.0000} expected={plan.checkValues[0]:0.0000} picked={picked} expectedPick={plan.checkTop[0]} x0={Read(plan.x)[0]:0.0000}");
    }

    // ---- The world ----

    const string ScenePath = "Assets/MangaWorld/MangaWorld.unity";

    /// Builds the manga world, then makes its cat the character: the script that runs the
    /// model, two speech balloons at its head, a board to type on, and a sheet of paper
    /// for every layer of the model on two lines behind it.
    [MenuItem("Huci/Build world")]
    public static HuciBrain BuildWorld()
    {
        // The script's Udon program, on a fresh clone.
        const string program = "Assets/Huci/Scripts/HuciBrain.asset";
        if (!File.Exists(program))
        {
            var made = ScriptableObject.CreateInstance<UdonSharp.UdonSharpProgramAsset>();
            made.sourceCsScript = AssetDatabase.LoadAssetAtPath<MonoScript>("Assets/Huci/Scripts/HuciBrain.cs");
            made.ScriptVersion = UdonSharp.UdonSharpProgramVersion.CurrentVersion;
            AssetDatabase.CreateAsset(made, program);
            AssetDatabase.SaveAssets();
        }
        WorldBuilder.Scene();
        var plan = Build();
        int layers = plan.config["layers"];
        var scene = UnityEditor.SceneManagement.EditorSceneManager.GetActiveScene();
        var cat = GameObject.Find("Cat");
        if (cat == null) throw new InvalidOperationException("The manga world has no cat.");
        var quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        var bold = AssetDatabase.LoadAssetAtPath<Font>("Assets/Huci/Fonts/ZenMaruGothic-700.ttf");
        var medium = AssetDatabase.LoadAssetAtPath<Font>("Assets/Huci/Fonts/ZenMaruGothic-500.ttf");
        Color ink = new Color(0.03f, 0.03f, 0.03f), paper = new Color(0.99f, 0.99f, 0.99f);

        var huci = new GameObject("Huci");
        huci.transform.position = cat.transform.position;

        Material Printed(string name, string shader, params (string key, object value)[] set)
        {
            var material = new Material(Shader.Find("Huci/" + shader));
            foreach (var (key, value) in set)
            {
                if (value is Texture texture) material.SetTexture(key, texture);
                else if (value is Vector2 size) material.SetVector(key, size);
                else material.SetFloat(key, Convert.ToSingle(value));
            }
            AssetDatabase.CreateAsset(material, $"{Generated}/{name}.mat");
            return material;
        }
        GameObject Sheet(string name, Transform parent, Vector3 at, Vector2 size, float yaw, Material material)
        {
            var sheet = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            sheet.transform.SetParent(parent, false);
            sheet.transform.localPosition = at;
            sheet.transform.localEulerAngles = new Vector3(0, yaw, 0);
            sheet.transform.localScale = new Vector3(size.x, size.y, 1);
            sheet.GetComponent<MeshFilter>().sharedMesh = quad;
            var renderer = sheet.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return sheet;
        }
        // Two balloons, the cat's answer and the visitor's line. Both hang from the cat's head
        // and place themselves in a plane that faces the viewer.
        var bubble = new GameObject("Balloons").transform;
        bubble.SetParent(huci.transform, false);
        bubble.localPosition = new Vector3(0, 0.36f, 0);
        var fonts = Path.Combine(Application.dataPath, "Huci/Fonts");
        var atlas = new Texture2D(2, 2, TextureFormat.R8, true, true) { name = "letters", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear };
        var drawn = new Texture2D(2, 2);
        drawn.LoadImage(File.ReadAllBytes(Path.Combine(fonts, "letters.png")));
        atlas.Reinitialize(drawn.width, drawn.height);
        atlas.SetPixels(drawn.GetPixels());
        atlas.Apply(true, false);
        AssetDatabase.CreateAsset(atlas, $"{Generated}/letters.asset");
        var metrics = File.ReadAllLines(Path.Combine(fonts, "letters.txt"));
        var cell = metrics[0].Split(' ').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        var advances = metrics[1].Split(' ').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        const float leading = 1.1f;
        // One balloon: its paper, and a mesh of letter quads with the texture they read their places from.
        (Material paper, Material letters, Texture2D glyphs) Balloon(string name, int slots, float em, Vector2 at, Vector3 tip, float bend)
        {
            var paper = Printed(name, "Bubble", ("_At", at), ("_Em", em), ("_Leading", leading), ("_Bend", bend), ("_Side", at.x > 0 ? 1 : -1), ("_Show", 0));
            paper.SetVector("_Tip", tip);
            var glyphs = new Texture2D(slots, 2, TextureFormat.RGBAFloat, false, true) { name = name + " glyphs", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Point };
            glyphs.SetPixels(Enumerable.Repeat(new Color(0, 0, -1, 0), slots * 2).ToArray());
            glyphs.Apply(false, false);
            AssetDatabase.CreateAsset(glyphs, $"{Generated}/{name} glyphs.asset");
            var letters = Printed(name + " letters", "Letters", ("_Atlas", atlas), ("_Glyphs", glyphs), ("_Slots", slots), ("_At", at), ("_Em", em), ("_Side", at.x > 0 ? 1 : -1),
                ("_Leading", leading), ("_Cell", cell[0] / cell[1]), ("_Show", 0));
            var corners = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
            var points = new List<Vector3>();
            var uv = new List<Vector2>();
            var which = new List<Vector2>();
            var triangles = new List<int>();
            for (int slot = 0; slot < slots; slot++)
            {
                foreach (var corner in corners)
                {
                    points.Add(corner - new Vector2(0.5f, 0.5f));
                    uv.Add(corner);
                    which.Add(new Vector2(slot, 0));
                }
                triangles.AddRange(new[] { slot * 4, slot * 4 + 2, slot * 4 + 1, slot * 4, slot * 4 + 3, slot * 4 + 2 });
            }
            // The shaders move everything, so the bounds are the room a balloon can be in.
            var room = new Bounds(Vector3.zero, Vector3.one * 8);
            var lettering = new Mesh { name = name + " letters" };
            lettering.SetVertices(points);
            lettering.SetUVs(0, uv);
            lettering.SetUVs(1, which);
            lettering.SetTriangles(triangles, 0);
            lettering.bounds = room;
            AssetDatabase.CreateAsset(lettering, $"{Generated}/{name} letters mesh.asset");
            var sheet = new Mesh { name = name + " paper" };
            sheet.SetVertices(corners.Select(c => (Vector3)(c - new Vector2(0.5f, 0.5f))).ToList());
            sheet.SetUVs(0, corners.ToList());
            sheet.SetTriangles(new[] { 0, 2, 1, 0, 3, 2 }, 0);
            sheet.bounds = room;
            AssetDatabase.CreateAsset(sheet, $"{Generated}/{name} paper mesh.asset");
            foreach (var (mesh, material, part) in new[] { (sheet, paper, "paper"), (lettering, letters, "letters") })
            {
                var thing = Sheet($"{name} {part}", bubble, Vector3.zero, Vector2.one, 0, material);
                thing.GetComponent<MeshFilter>().sharedMesh = mesh;
            }
            return (paper, letters, glyphs);
        }
        // Its answer, up and to the viewer's right of Huci, the tail curving to its ear.
        var (balloon, saidLetters, saidGlyphs) = Balloon("balloon", 128, 0.066f, new Vector2(0.34f, 0.27f), new Vector3(0.115f, 0.075f, 0), 0.7f);
        // The visitor's line, low on the other side, its tail towards whoever stands in front.
        var (caption, heardLetters, heardGlyphs) = Balloon("caption", 80, 0.056f, new Vector2(-0.5f, -0.4f), new Vector3(-0.03f, -0.3f, 1), -0.5f);

        // A white line around the cat, so it reads against dark tones and at night.
        var fur = new Material(cat.GetComponentInChildren<MeshRenderer>().sharedMaterial) { name = "Cat" };
        fur.SetFloat("_Rim", 0.0045f);
        AssetDatabase.DeleteAsset($"{Generated}/cat.mat");
        AssetDatabase.CreateAsset(fur, $"{Generated}/cat.mat");
        foreach (var part in cat.GetComponentsInChildren<MeshRenderer>()) part.sharedMaterial = fur;
        // The girl stands further off, by the railway, so the cat is the one in front.
        var girl = GameObject.Find("Girl");
        if (girl != null)
        {
            var away = girl.transform.position + new Vector3(2.3f, 0, 2.9f);
            away.y = WorldBuilder.Ground(away.x, -away.z) - 0.01f;
            girl.transform.position = away;
        }

        // The panel to type on, beside the stone on the side visitors come from.
        var panelSize = new Vector2(1.12f, 0.46f);
        var desk = new GameObject("Panel").transform;
        desk.SetParent(huci.transform, false);
        var inkLine = Printed("ink", "Ink");
        float standing = WorldBuilder.Ground(cat.transform.position.x + 1.55f, -(cat.transform.position.z - 1.3f));
        desk.position = new Vector3(cat.transform.position.x + 1.55f, standing + 1.12f, cat.transform.position.z - 1.3f);
        desk.localEulerAngles = new Vector3(0, -24, 0);
        Sheet("Sheet", desk, new Vector3(0, 0, 0.004f), panelSize, 0, Printed("panel", "Card", ("_Size", panelSize)));
        var post = GameObject.CreatePrimitive(PrimitiveType.Cube);
        post.name = "Post";
        post.transform.SetParent(desk, false);
        post.transform.localPosition = new Vector3(0, -0.7f, 0.03f);
        post.transform.localScale = new Vector3(0.05f, 1.4f, 0.05f);
        post.GetComponent<Renderer>().sharedMaterial = inkLine;
        var canvasObject = new GameObject("Canvas", typeof(Canvas), typeof(UnityEngine.UI.GraphicRaycaster), typeof(VRC.SDK3.Components.VRCUiShape));
        canvasObject.transform.SetParent(desk, false);
        canvasObject.transform.localScale = Vector3.one * 0.001f;
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
        canvasObject.GetComponent<RectTransform>().sizeDelta = panelSize * 1000;
        UnityEngine.UI.Text Label(string name, Transform parent, Vector2 at, Vector2 size, Font font, int points, Color colour, TextAnchor anchor)
        {
            var label = new GameObject(name, typeof(UnityEngine.UI.Text)).GetComponent<UnityEngine.UI.Text>();
            label.transform.SetParent(parent, false);
            label.rectTransform.anchoredPosition = at;
            label.rectTransform.sizeDelta = size;
            label.font = font;
            label.fontSize = points;
            label.color = colour;
            label.alignment = anchor;
            label.raycastTarget = false;
            return label;
        }
        // A rectangle of paper with a pen line around it.
        UnityEngine.UI.Image Box(string name, Transform parent, Vector2 at, Vector2 size, Color fill)
        {
            var box = new GameObject(name, typeof(UnityEngine.UI.Image), typeof(UnityEngine.UI.Outline));
            box.transform.SetParent(parent, false);
            box.GetComponent<RectTransform>().anchoredPosition = at;
            box.GetComponent<RectTransform>().sizeDelta = size;
            box.GetComponent<UnityEngine.UI.Image>().color = fill;
            box.GetComponent<UnityEngine.UI.Outline>().effectColor = ink;
            box.GetComponent<UnityEngine.UI.Outline>().effectDistance = new Vector2(3, -3);
            return box.GetComponent<UnityEngine.UI.Image>();
        }
        Label("Title", canvasObject.transform, new Vector2(-300, 172), new Vector2(460, 60), bold, 50, ink, TextAnchor.MiddleLeft).text = "Talk to Huci";
        var status = Label("Status", canvasObject.transform, new Vector2(230, 172), new Vector2(520, 60), medium, 32, ink, TextAnchor.MiddleRight);
        var field = Box("Input", canvasObject.transform, new Vector2(-90, 78), new Vector2(820, 96), paper);
        var input = field.gameObject.AddComponent<UnityEngine.UI.InputField>();
        input.textComponent = Label("Text", field.transform, Vector2.zero, new Vector2(770, 84), medium, 50, ink, TextAnchor.MiddleLeft);
        input.textComponent.supportRichText = false;
        input.textComponent.horizontalOverflow = HorizontalWrapMode.Overflow;
        var hint = Label("Hint", field.transform, Vector2.zero, new Vector2(770, 84), medium, 50, new Color(0.55f, 0.55f, 0.55f), TextAnchor.MiddleLeft);
        hint.text = "Type here";
        input.placeholder = hint;
        input.characterLimit = 80;
        var buttons = new List<(UnityEngine.UI.Button button, string call)>();
        void Button(string text, string call, Vector2 at, Vector2 size, bool filled)
        {
            var box = Box(text, canvasObject.transform, at, size, filled ? ink : paper);
            Label("Text", box.transform, Vector2.zero, size, bold, filled ? 46 : 26, filled ? paper : ink, TextAnchor.MiddleCenter).text = text;
            buttons.Add((box.gameObject.AddComponent<UnityEngine.UI.Button>(), call));
        }
        Button("Send", nameof(HuciBrain.Say), new Vector2(430, 78), new Vector2(180, 96), true);
        string[] presets = { "Who are you?", "What do you do all day?", "Tell me a joke", "Can you see me?" };
        for (int i = 0; i < presets.Length; i++) Button(presets[i], "Preset" + i, new Vector2(-396 + i * 264, -40), new Vector2(250, 64), false);
        Label("Note", canvasObject.transform, new Vector2(0, -150), new Vector2(1040, 80), medium, 27, ink, TextAnchor.MiddleCenter).text =
            "Huci is a small language model that runs in shaders on your own graphics card. Huci gets things wrong.";

        // The sheets hang on two sagging lines behind Huci, on the side of the railway, the
        // first fifteen layers on the near line and the rest on the far one.
        var hung = new GameObject("Layers").transform;
        var sheetSize = new Vector2(0.56f, 0.84f);
        var centre = cat.transform.position;
        float floor = WorldBuilder.Ground(centre.x, -centre.z);
        int perLine = (layers + 1) / 2;
        Vector3 Along(int row, float l) // a point on a line, l in sheets from its left end
        {
            float u = (l + 0.5f) / perLine, radius = row == 0 ? 4.3f : 5.9f, arc = row == 0 ? 136f : 150f;
            float radians = (u - 0.5f) * arc * Mathf.Deg2Rad, sag = (row == 0 ? 0.42f : 0.5f) * 4 * u * (1 - u);
            return new Vector3(centre.x + Mathf.Sin(radians) * radius, floor + (row == 0 ? 2.4f : 2.95f) - sag, centre.z + Mathf.Cos(radians) * radius);
        }
        void Strip(string name, Vector3 from, Vector3 to, float thick)
        {
            var across = Vector3.Cross(to - from, Vector3.up);
            var strip = Sheet(name, hung, (from + to) / 2, new Vector2((to - from).magnitude, thick), 0, inkLine);
            strip.transform.rotation = Quaternion.LookRotation(across, Vector3.Cross(across, to - from));
        }
        var random = new System.Random(4);
        float Random(float range) => ((float)random.NextDouble() * 2 - 1) * range;
        for (int l = 0; l < layers; l++)
        {
            // The near line runs left to right, the far line back again.
            int row = l / perLine, place = row == 0 ? l : perLine - 1 - (l - perLine);
            Vector3 top = Along(row, place), next = Along(row, place + 0.5f), before = Along(row, place - 0.5f);
            float yaw = Mathf.Atan2(top.x - centre.x, top.z - centre.z) * Mathf.Rad2Deg;
            float slope = Mathf.Atan2(next.y - before.y, new Vector2(next.x - before.x, next.z - before.z).magnitude) * Mathf.Rad2Deg;
            var printed = Printed($"layer {l:00}", "Screen", ("_MainTex", plan.stores[l]), ("_Rows", plan.config["ctx"]), ("_Layer", l), ("_Size", sheetSize), ("_Atlas", atlas));
            var sheet = Sheet($"Layer {l:00}", hung, top, sheetSize, 0, printed);
            // Each hangs from the line where the line is, turned a little, like washing in the wind.
            sheet.transform.rotation = Quaternion.Euler(Random(5), yaw + Random(9), slope * (yaw > 0 ? -1 : 1) * 0.6f + Random(3));
            sheet.transform.position = top - sheet.transform.up * (sheetSize.y / 2 + 0.03f);
            foreach (int side in new[] { -1, 1 }) // two pegs
                Sheet("Peg", sheet.transform, new Vector3(0.3f * side, 0.52f, -0.002f), new Vector2(0.028f / sheetSize.x, 0.075f / sheetSize.y), 0, inkLine);
            Strip("Line", before, next, 0.011f);
        }
        for (int row = 0; row < 2; row++)
        {
            foreach (float end in new[] { -0.5f, perLine - 0.5f })
            {
                var at = Along(row, end);
                float foot = WorldBuilder.Ground(at.x, -at.z);
                var pole = GameObject.CreatePrimitive(PrimitiveType.Cube);
                pole.name = "Pole";
                pole.transform.SetParent(hung, false);
                pole.transform.position = new Vector3(at.x, (foot + at.y + 0.14f) / 2, at.z);
                pole.transform.localScale = new Vector3(0.035f, at.y + 0.14f - foot, 0.035f);
                pole.GetComponent<Renderer>().sharedMaterial = inkLine;
            }
        }

        var wav = Path.Combine(Application.dataPath, "Huci/Generated/blip.wav");
        File.WriteAllBytes(wav, Blip());
        AssetDatabase.ImportAsset($"{Generated}/blip.wav");
        var voice = huci.AddComponent<AudioSource>();
        voice.playOnAwake = false;
        voice.spatialBlend = 1;
        voice.volume = 0.3f;

        var brain = UdonSharpEditor.UdonSharpUndo.AddComponent<HuciBrain>(huci);
        brain.passes = plan.passes.ToArray();
        brain.targets = plan.targets.ToArray();
        brain.body = plan.body;
        brain.log = plan.log;
        brain.blank = plan.blank;
        brain.context = plan.config["ctx"];
        brain.system = plan.system;
        brain.vocabFile = Text("vocab");
        brain.mergesFile = Text("merges");
        brain.input = input;
        brain.saidLetters = saidLetters;
        brain.heardLetters = heardLetters;
        brain.saidGlyphs = saidGlyphs;
        brain.heardGlyphs = heardGlyphs;
        brain.advances = advances;
        brain.leading = leading;
        brain.status = status;
        brain.voice = voice;
        brain.blip = AssetDatabase.LoadAssetAtPath<AudioClip>($"{Generated}/blip.wav");
        brain.cat = cat.transform;
        brain.balloon = balloon;
        brain.caption = caption;
        UdonSharpEditor.UdonSharpEditorUtility.CopyProxyToUdon(brain);
        var udon = UdonSharpEditor.UdonSharpEditorUtility.GetBackingUdonBehaviour(brain);
        foreach (var (button, call) in buttons) UnityEditor.Events.UnityEventTools.AddStringPersistentListener(button.onClick, udon.SendCustomEvent, call);

        UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene, ScenePath);
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        Debug.Log("HUCI world built");
        return brain;
    }

    static TextAsset Text(string name)
    {
        File.Copy(Path.Combine(ModelDir, name + ".txt"), Path.Combine(Application.dataPath, $"Huci/Generated/{name}.txt"), true);
        AssetDatabase.ImportAsset($"{Generated}/{name}.txt");
        return AssetDatabase.LoadAssetAtPath<TextAsset>($"{Generated}/{name}.txt");
    }

    /// A short, soft tone as a 16-bit mono WAV file.
    static byte[] Blip()
    {
        const int rate = 22050, count = 1500;
        using (var stream = new MemoryStream())
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + count * 2);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(count * 2);
            for (int i = 0; i < count; i++)
            {
                float t = i / (float)rate, fade = Mathf.Sin(Mathf.PI * i / count);
                writer.Write((short)(Mathf.Sin(2 * Mathf.PI * (620 + 500 * t * 10) * t) * fade * 0.5f * short.MaxValue));
            }
            return stream.ToArray();
        }
    }

    /// A picture is taken of one of its tidier answers: short, and nothing said twice.
    static bool Tidy(string answer)
    {
        if (answer.Length < 34 || answer.Length > 64 || answer.Contains(", and I am")) return false;
        var seen = new HashSet<string>();
        string last = "";
        foreach (var word in answer.ToLowerInvariant().Split(new[] { ' ', ',', '.', '?', '!' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (word.Length > 3 && !seen.Add(word)) return false;
            if (!seen.Add(last + " " + word)) return false; // the same two words in a row, twice
            last = word;
        }
        return true;
    }

    /// Builds the world, checks the passes against the reference and the tokenizer against
    /// the exported samples, runs a few exchanges through the script and takes the pictures.
    public static void BuildWorldAndTest()
    {
        var brain = BuildWorld();
        brain.staged = 0; // pictures: the builder keeps the balloons' clock
        brain.cooldown = 0;
        Test(BuildPlanFrom(brain));
        brain.Init();
        while (!brain.IsReady()) brain.Load();
        int wrong = 0, samples = 0;
        foreach (var line in File.ReadAllLines(Path.Combine(ModelDir, "samples.txt")))
        {
            var f = line.Split('\t');
            brain.Encode(f[1]);
            var ids = string.Join(" ", Enumerable.Range(0, brain.EncodedLength()).Select(brain.Encoded));
            samples++;
            if (ids != f[0]) { wrong++; Debug.Log($"HUCI TOKENIZER differs on '{f[1]}': {ids} expected {f[0]}"); }
        }
        Debug.Log($"HUCI TOKENIZER {samples - wrong} of {samples} samples match");

        var reader = new Texture2D(brain.log.width, 1, TextureFormat.RGBA32, false, true);
        foreach (var line in new[] { "who are you?", "what do you do all day" }.Concat(Enumerable.Repeat("can you see me?", 24)))
        {
            // The pictures show the last exchange. The question is asked again until the answer
            // is one of the tidier ones, as someone taking a picture would.
            if (line == brain.Asked() && Tidy(brain.Answer())) break;
            if (line == brain.Asked()) brain.Forget(); // asked again as a first question, not as a tenth
            brain.Ask(line);
            int frames = 0;
            for (; brain.IsBusy() && frames < 4000; frames++)
            {
                brain.Step(110);
                RenderTexture.active = brain.log;
                reader.ReadPixels(new Rect(0, 0, brain.log.width, 1), 0, 0);
                RenderTexture.active = null;
                brain.Heard(reader.GetPixels32(), brain.Logged());
                brain.Settle();
            }
            Debug.Log($"HUCI CHAT > {line} | {brain.Answer()} | {frames} frames");
        }
        brain.balloon.SetFloat("_Show", 1);
        brain.caption.SetFloat("_Show", 1);
        brain.saidLetters.SetFloat("_Show", 1);
        brain.heardLetters.SetFloat("_Show", 1);
        Shader.SetGlobalFloat("_UdonHuciLayer", -10); // Huci has finished: no layer is being computed
        Shader.SetGlobalFloat("_UdonNow", 1000);      // and the lettering has settled
        var cat = GameObject.Find("Cat").transform;
        var head = cat.Find("Head");
        string shots = System.Environment.GetEnvironmentVariable("HUCI_SHOTS") ?? Path.GetFullPath(Path.Combine(Application.dataPath, "../Shots"));
        // Huci and its balloon face the camera, as they face a visitor in the world.
        void Picture(string name, Vector3 from, Vector3 to, int hour, float fov)
        {
            var flat = from - cat.position;
            flat.y = 0;
            cat.rotation = Quaternion.LookRotation(flat);
            head.localRotation = Quaternion.Euler(Mathf.Clamp(-Mathf.Atan2(from.y - head.position.y, flat.magnitude) * Mathf.Rad2Deg, -30, 25), 0, 0);
            Shot($"{shots}/{name}.png", from, to, hour, fov);
        }
        var p = cat.position;
        // Low and close, from its right, so the sea and the sky are behind its head.
        Picture("world", p + new Vector3(0.72f, 0.48f, -2.3f), p + new Vector3(0.06f, 0.36f, 0), 0, 42);
        Picture("world-night", p + new Vector3(0.72f, 0.48f, -2.3f), p + new Vector3(0.06f, 0.36f, 0), 2, 42);
        Picture("world-wide", p + new Vector3(1.6f, 1.3f, -5.2f), p + new Vector3(-0.2f, 1.5f, 1.5f), 0, 52);
        // The same view with nothing said, for the web page, which draws its own balloons.
        var shown = new[] { brain.balloon, brain.caption, brain.saidLetters, brain.heardLetters };
        foreach (var material in shown) material.SetFloat("_Show", 0);
        Picture("stage", p + new Vector3(0.72f, 0.48f, -2.3f), p + new Vector3(0.06f, 0.36f, 0), 0, 42);
        Picture("stage-night", p + new Vector3(0.72f, 0.48f, -2.3f), p + new Vector3(0.06f, 0.36f, 0), 2, 42);
        foreach (var material in shown) material.SetFloat("_Show", 1);

        // HUCI_FILM: frames of one exchange as it happens, fifteen a second, for a clip.
        if (Environment.GetEnvironmentVariable("HUCI_FILM") == null) return;
        Picture("world", p + new Vector3(0.72f, 0.48f, -2.3f), p + new Vector3(0.06f, 0.36f, 0), 0, 42);
        string film = $"{shots}/film";
        for (int take = 0; take < 16; take++)
        {
            if (Directory.Exists(film)) Directory.Delete(film, true);
            Directory.CreateDirectory(film);
            float clock = 2000 + take * 100;
            int frame = 0;
            void Frame()
            {
                Shader.SetGlobalFloat("_UdonNow", clock);
                Shader.SetGlobalFloat("_UdonHuciLayer", brain.Layer());
                Shot($"{film}/{frame++:000}.png", p + new Vector3(0.72f, 0.48f, -2.3f), p + new Vector3(0.06f, 0.36f, 0), 0, 42, clock - 2000 - take * 100, 1);
            }
            brain.Forget();
            brain.staged = clock;
            brain.Ask("can you see me?");
            for (int steps = 0; brain.IsBusy() && steps < 6000; steps++)
            {
                brain.staged = clock;
                brain.Step(62);
                RenderTexture.active = brain.log;
                reader.ReadPixels(new Rect(0, 0, brain.log.width, 1), 0, 0);
                RenderTexture.active = null;
                brain.Heard(reader.GetPixels32(), brain.Logged());
                brain.Settle();
                if (!brain.Replying()) continue; // its prompt is still being read
                clock += 1f / 15;
                Frame();
            }
            brain.staged = clock;
            for (int hold = 0; hold < 36; hold++)
            {
                clock += 1f / 15;
                Frame();
            }
            Debug.Log($"HUCI FILM take {take}: {brain.Answer()} | {frame} frames");
            if (Tidy(brain.Answer())) break;
        }
    }

    /// Builds the scene into a world file VRChat can open locally, without the SDK panel.
    /// HUCI_ASK sets lines that are asked automatically after loading, for testing in the client.
    public static void BuildFile()
    {
        var target = UnityEditor.Build.NamedBuildTarget.Standalone;
        string before = PlayerSettings.GetScriptingDefineSymbols(target);
        if (!UpdateLayers.AreLayersSetup()) UpdateLayers.SetupEditorLayers();
        if (!UpdateLayers.IsCollisionLayerMatrixSetup()) UpdateLayers.SetupCollisionLayerMatrix();
        VRC.Editor.EnvConfig.ConfigurePlayerSettings();
        AssetDatabase.SaveAssets();
        if (PlayerSettings.GetScriptingDefineSymbols(target) != before) throw new InvalidOperationException("The project was set up. Run it again.");
        var scene = UnityEditor.SceneManagement.EditorSceneManager.OpenScene(ScenePath, UnityEditor.SceneManagement.OpenSceneMode.Single);
        var brain = UnityEngine.Object.FindObjectOfType<HuciBrain>();
        brain.autoAsk = Environment.GetEnvironmentVariable("HUCI_ASK") ?? "";
        UdonSharpEditor.UdonSharpEditorUtility.CopyProxyToUdon(brain);
        UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(scene);
        UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene);
        if (!VRC.SDKBase.Editor.BuildPipeline.VRCBuildPipelineCallbacks.OnVRCSDKBuildRequested(VRC.SDKBase.Editor.BuildPipeline.VRCSDKRequestedBuildType.Scene))
            throw new InvalidOperationException("A check stopped the build.");
        VRC.SDKBase.Editor.VRC_SdkBuilder.shouldBuildUnityPackage = false;
        VRC.SDKBase.Editor.VRC_SdkBuilder.PreBuildBehaviourPackaging();
        if (!VRC.SDKBase.Editor.VRC_SdkBuilder.RunExportSceneResource()) throw new InvalidOperationException("The SDK did not build the world.");
        string made = UnityEngine.Networking.UnityWebRequest.UnEscapeURL(EditorPrefs.GetString("lastVRCPath"));
        string copy = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/AppData/LocalLow/VRChat/VRChat/Worlds/huci.vrcw";
        File.Copy(made, copy, true);
        Debug.Log($"HUCI world file {new FileInfo(copy).Length / 1e6:0} MB, asks '{brain.autoAsk}'");
    }

    /// Renders the scene to a PNG, with the manga shaders set for an hour of the day
    /// (0 noon, 1 sunset, 2 night) the way the world's own script sets them while playing.
    static void Shot(string path, Vector3 from, Vector3 to, int hour = 0, float fov = 60, float time = 0, int over = 2)
    {
        var line = UnityEngine.Object.FindObjectOfType<Line>();
        UdonSharpEditor.UdonSharpEditorUtility.CopyUdonToProxy(line);
        var still = new Texture2D(1, 1, TextureFormat.RGHalf, false, true);
        still.SetPixel(0, 0, new Color(-0.42f, 0.03f, 0f));
        still.Apply();
        Shader.SetGlobalTexture("_UdonNoise", line.noise);
        Shader.SetGlobalTexture("_UdonAir", still);
        Shader.SetGlobalFloat("_UdonPeople", 0f);
        Shader.SetGlobalFloat("_UdonT", 21f + time);
        Shader.SetGlobalVector("_UdonFlash", Vector4.zero);
        Shader.SetGlobalVector("_UdonHuciAsker", Vector4.zero); // the one who asked is the one looking
        Shader.SetGlobalVectorArray("_UdonFeet", new Vector4[8]);
        Shader.SetGlobalVectorArray("_UdonPush", new Vector4[8]);
        Shader.SetGlobalVector("_UdonHour", new Vector4(hour == 0 ? 1 : 0, hour == 1 ? 1 : 0, hour == 2 ? 1 : 0, 1));
        var camera = Camera.main;
        camera.transform.position = from;
        camera.transform.LookAt(to);
        camera.fieldOfView = fov;
        // Drawn at twice the size and brought down, so thin lines and grass are as smooth as in a headset.
        var big = new RenderTexture(1920 * over, 1080 * over, 24, RenderTextureFormat.ARGB32) { antiAliasing = 8 };
        var rt = new RenderTexture(1920, 1080, 0, RenderTextureFormat.ARGB32);
        camera.targetTexture = big;
        camera.Render();
        Graphics.Blit(big, rt);
        var image = new Texture2D(rt.width, rt.height, TextureFormat.RGB24, false);
        RenderTexture.active = rt;
        image.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        RenderTexture.active = null;
        camera.targetTexture = null;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllBytes(path, image.EncodeToPNG());
        big.Release();
        rt.Release();
        foreach (var made in new UnityEngine.Object[] { big, rt, image, still }) UnityEngine.Object.DestroyImmediate(made);
    }

    /// The passes of a built scene with the reference values of the export, for Test.
    static Plan BuildPlanFrom(HuciBrain brain)
    {
        var plan = new Plan { passes = brain.passes.ToList(), targets = brain.targets.ToList(), body = brain.body, log = brain.log };
        foreach (var line in File.ReadAllLines(Path.Combine(ModelDir, "model.txt")))
        {
            var f = line.Split(' ');
            if (f[0] == "check_ids") plan.checkIds = f.Skip(1).Select(int.Parse).ToArray();
            else if (f[0] == "check_top") plan.checkTop = f.Skip(1).Select(int.Parse).ToArray();
            else if (f[0] == "check_values") plan.checkValues = f.Skip(1).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
        }
        plan.logits = plan.targets[plan.targets.Count - 3];
        plan.picked = plan.targets[plan.targets.Count - 2];
        plan.x = plan.targets[0];
        return plan;
    }
}
