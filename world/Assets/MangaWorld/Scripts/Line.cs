using UdonSharp;
using UnityEngine;
using VRC.SDK3.Rendering;
using VRC.SDK3.UdonNetworkCalling;
using VRC.SDKBase;
using VRC.Udon.Common;
using VRC.Udon.Common.Interfaces;

/// The hour, the wind and the train. The train follows the clock of the server, so everybody sees the same one without syncing it.
[UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
public class Line : UdonSharpBehaviour
{
    public const float Cycle = 72f,
        Arrive = 14f,
        Leave = 42f,
        Gone = 56f,
        Turn = 64f,
        Far = 150f,
        Halt = -13f;

    [UdonSynced]
    int chosen = -1; // -1: every train brings the next hour

    [UdonSynced]
    bool still;

    public Texture2D noise;
    public Texture air;
    public Transform train,
        leavesA,
        leavesB,
        plate,
        catHead,
        marker;
    public GameObject cabin;
    public VRCStation[] seats;
    public Light sun;
    public MeshRenderer[] shells,
        echoes;
    public MeshFilter[] shellShapes,
        echoShapes;
    public Mesh[] kinds;
    public AudioSource[] booms;
    public AudioClip boom,
        crackle,
        whistle,
        bell,
        meow,
        puff;
    public MeshRenderer[] words;
    public AudioSource windSound,
        seaSound,
        cricketSound,
        trainSound,
        bellSound,
        catSound,
        puffSound;

    [HideInInspector]
    public float hour,
        trainX,
        trainSpeed;

    [HideInInspector]
    public Vector4 weights = new Vector4(1f, 0f, 0f, 1f);

    int idHour,
        idT,
        idFlash,
        idFeet,
        idPush,
        idPeople,
        idTrain,
        idGust,
        idAge,
        idSeed,
        idHang,
        idShape,
        idGrey,
        idRow;
    double clock;
    bool set,
        moving;
    float wind = 1f,
        t,
        gust,
        swing,
        swingSpeed,
        nextPress,
        nextPeople,
        clack,
        flash;
    Vector4 gustAt;
    Vector3 flashAt;
    VRCPlayerApi me;
    VRCPlayerApi[] all = new VRCPlayerApi[80];
    int count;
    Vector4[] feet = new Vector4[8],
        push = new Vector4[8];
    Vector3[] was = new Vector3[8];
    int[] whose = new int[8];
    float[] ages = new float[8],
        wordAges = new float[6],
        boomAt = new float[8];
    int[] shellKind = new int[8];
    int made,
        wordsMade;
    double lastSlot = -1;
    MaterialPropertyBlock block;

    void Start()
    {
        idHour = VRCShader.PropertyToID("_UdonHour");
        idT = VRCShader.PropertyToID("_UdonT");
        idFlash = VRCShader.PropertyToID("_UdonFlash");
        idFeet = VRCShader.PropertyToID("_UdonFeet");
        idPush = VRCShader.PropertyToID("_UdonPush");
        idPeople = VRCShader.PropertyToID("_UdonPeople");
        idTrain = VRCShader.PropertyToID("_UdonTrain");
        idGust = VRCShader.PropertyToID("_UdonGust");
        idAge = VRCShader.PropertyToID("_Age");
        idSeed = VRCShader.PropertyToID("_Seed");
        idHang = VRCShader.PropertyToID("_Hang");
        idShape = VRCShader.PropertyToID("_Shape");
        idGrey = VRCShader.PropertyToID("_Grey");
        idRow = VRCShader.PropertyToID("_Row");
        VRCShader.SetGlobalTexture(VRCShader.PropertyToID("_UdonNoise"), noise);
        VRCShader.SetGlobalTexture(VRCShader.PropertyToID("_UdonAir"), air);
        block = new MaterialPropertyBlock();
        me = Networking.LocalPlayer;
        for (int i = 0; i < 8; i++)
        {
            ages[i] = 9f;
            whose[i] = -1;
            shells[i].enabled = false;
            echoes[i].enabled = false;
        }
        for (int i = 0; i < 6; i++)
        {
            wordAges[i] = 9f;
            words[i].enabled = false;
        }
        me.SetWalkSpeed(2.6f);
        me.SetRunSpeed(4.6f);
        me.SetStrafeSpeed(2.6f);
        me.SetJumpImpulse(3.2f);
        moving = true;
        cabin.SetActive(false);
    }

    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.05f);
        double server = Networking.GetServerTimeInSeconds();
        clock += Time.deltaTime;
        double off = server - clock;
        if (!set || off > 0.4 || off < -0.4)
            clock = server;
        else
            clock += off * dt;
        wind = Mathf.MoveTowards(wind, still ? 0f : 1f, dt * 0.7f);
        t += dt * wind;
        if (t > 14400f)
            t = 0f;

        Ride();
        Hour(dt);
        People(dt);
        VRCShader.SetGlobalVector(idHour, weights);
        VRCShader.SetGlobalFloat(idT, t);
        gust = Mathf.MoveTowards(gust, 0f, dt * 1.6f);
        gustAt.z = gust;
        VRCShader.SetGlobalVector(idGust, gustAt);
        Fireworks(dt);
        Words(dt);

        // the plate hangs in the wind
        float blow = wind * (0.34f + 0.24f * Mathf.Sin(t * 0.9f) * Mathf.Sin(t * 0.37f));
        Vector3 near = plate.position - me.GetPosition();
        near.y = 0f;
        float shove = near.sqrMagnitude < 3f ? me.GetVelocity().magnitude * 0.25f : 0f;
        swingSpeed +=
            (
                -swing * 26f
                - swingSpeed * 1.5f
                - blow * 0.75f
                + shove
                + Mathf.Sin(t * 2.3f) * 0.3f * wind
            ) * dt;
        swing = Mathf.Clamp(swing + swingSpeed * dt, -0.14f, 0.14f);
        plate.localRotation = Quaternion.Euler(swing * -40f, 0f, swing * 57.3f);

        // the cat watches you
        // in the space of her body, which turns as well
        Vector3 to = catHead.parent.InverseTransformDirection(
            me.GetTrackingData(VRCPlayerApi.TrackingDataType.Head).position - catHead.position
        );
        Quaternion look = Quaternion.identity;
        if (to.magnitude < 9f)
        {
            float yaw = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            look = Quaternion.Euler(
                Mathf.Clamp(
                    -Mathf.Atan2(to.y, new Vector2(to.x, to.z).magnitude) * Mathf.Rad2Deg,
                    -30f,
                    25f
                ),
                Mathf.Clamp(yaw, -100f, 100f),
                0f
            );
        }
        catHead.localRotation = Quaternion.Slerp(
            catHead.localRotation,
            look,
            1f - Mathf.Exp(-dt * 3f)
        );

        windSound.volume = Mathf.Lerp(
            windSound.volume,
            wind * (0.16f + 0.1f * weights.x) + gust * 0.1f,
            dt * 2f
        );
        cricketSound.volume = weights.z * 0.09f + weights.y * 0.02f;
        set = true;
    }

    // ---- the train: comes in, waits, leaves, turns the hour out at sea and comes back
    void Ride()
    {
        double turns = System.Math.Floor(clock / Cycle);
        float p = (float)(clock - turns * Cycle),
            x,
            v,
            open = 0f,
            top = 3f * Far / Arrive;
        if (p < Arrive)
        {
            float k = 1f - p / Arrive;
            x = Halt + Far * k * k * k;
            v = -top * k * k;
        }
        else if (p < Leave)
        {
            x = Halt;
            v = 0f;
            open = Mathf.Clamp01(Mathf.Min((p - Arrive - 0.5f) / 1.6f, (Leave - 1f - p) / 1.6f));
        }
        else if (p < Gone)
        {
            float k = (p - Leave) / Arrive;
            x = Halt - Far * k * k * k;
            v = -top * k * k;
        }
        else if (p < Turn)
        {
            x = Halt - Far - top * (p - Gone);
            v = -top;
        }
        else
        {
            x = Halt + Far + top * (Cycle - p);
            v = -top;
        }
        trainX = x;
        trainSpeed = v;
        train.localPosition = new Vector3(x, 0f, 0f);
        open = open * open * (3f - 2f * open);
        leavesA.localPosition = new Vector3(-0.54f * open, 0f, 0f);
        leavesB.localPosition = new Vector3(0.54f * open, 0f, 0f);
        bool go = p < Arrive - 0.05f || p > Leave - 0.05f;
        if (go != moving || !set)
        {
            moving = go;
            cabin.SetActive(!go);
            for (int i = 0; i < seats.Length; i++)
                seats[i].disableStationExit = go;
            if (set && !go)
                bellSound.PlayOneShot(bell, 0.7f);
        }
        VRCShader.SetGlobalVector(idTrain, new Vector4(x, x + 35.8f, 13.9f, v));
        trainSound.volume = Mathf.Clamp01(-v / top * 1.3f) * 0.8f;
        trainSound.pitch = 0.55f + 0.5f * Mathf.Clamp01(-v / top);
        float s = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((p - 60f) / 8f));
        int a = (int)(turns - System.Math.Floor(turns / 3) * 3);
        aim = chosen >= 0 ? One(chosen) : Vector3.Lerp(One(a), One((a + 1) % 3), s);
        hour =
            chosen >= 0 ? chosen
            : a == 2 ? 2f * (1f - s)
            : a + s;
        if (v < -4f && p < Gone && Time.time > clack && weights.z < 0.5f && x < 40f && x > -50f)
        {
            Say(0, new Vector3(Mathf.Clamp(x + 11f, -16f, 16f), 5.3f, 13f), 1.5f);
            clack = Time.time + 2.2f;
        }
    }

    Vector3 aim;

    Vector3 One(int i)
    {
        return new Vector3(i == 0 ? 1f : 0f, i == 1 ? 1f : 0f, i == 2 ? 1f : 0f);
    }

    void Hour(float dt)
    {
        Vector3 w = new Vector3(weights.x, weights.y, weights.z);
        w = set ? Vector3.Lerp(w, aim, 1f - Mathf.Exp(-dt * 1.4f)) : aim;
        weights = new Vector4(w.x, w.y, w.z, wind);
        Vector3 m = marker.localPosition;
        m.x = Mathf.Lerp(m.x, (hour - 1f) * 0.4242f, set ? 1f - Mathf.Exp(-dt * 4f) : 1f);
        marker.localPosition = m;
        sun.intensity = w.x * 1f + w.y * 0.7f + w.z * 0.32f;
        float g = w.x * 0.62f + w.y * 0.34f + w.z * 0.16f;
        RenderSettings.ambientLight = new Color(g, g, g);
        sun.transform.rotation = Quaternion.Slerp(
            Quaternion.Euler(48f, 215f, 0f),
            Quaternion.Euler(16f, 115f, 0f),
            w.y
        );
    }

    // ---- people part the grass and ring the water
    public override void OnPlayerJoined(VRCPlayerApi player)
    {
        nextPeople = 0f;
    }

    public override void OnPlayerLeft(VRCPlayerApi player)
    {
        nextPeople = 0f;
    }

    void People(float dt)
    {
        if (Time.time > nextPeople)
        {
            count = VRCPlayerApi.GetPlayerCount();
            VRCPlayerApi.GetPlayers(all);
            nextPeople = Time.time + 2f;
        }
        int n = 0;
        for (int i = 0; i < count && n < 8; i++)
        {
            VRCPlayerApi p = all[i];
            if (!Utilities.IsValid(p))
                continue;
            Vector3 at = p.GetPosition();
            if (whose[n] != p.playerId)
            {
                whose[n] = p.playerId;
                was[n] = at;
                push[n] = Vector4.zero;
            }
            Vector3 v = (at - was[n]) / Mathf.Max(Time.deltaTime, 0.001f);
            was[n] = at;
            if (v.sqrMagnitude > 100f)
                v = Vector3.zero;
            Vector3 k = Vector3.Lerp(push[n], v, 1f - Mathf.Exp(-dt * 8f));
            push[n] = new Vector4(k.x, 0f, k.z, 0f);
            feet[n] = new Vector4(at.x, at.y, at.z, new Vector2(k.x, k.z).magnitude);
            n++;
        }
        VRCShader.SetGlobalVectorArray(idFeet, feet);
        VRCShader.SetGlobalVectorArray(idPush, push);
        VRCShader.SetGlobalFloat(idPeople, n);
    }

    // ---- touch the sky
    public override void InputUse(bool value, UdonInputEventArgs args)
    {
        if (!value || Time.time < nextPress)
            return;
        VRCPlayerApi.TrackingData head = me.GetTrackingData(VRCPlayerApi.TrackingDataType.Head);
        Vector3 d = head.rotation * Vector3.forward;
        if (me.IsUserInVR())
            d = (
                me.GetTrackingData(
                    args.handType == HandType.LEFT
                        ? VRCPlayerApi.TrackingDataType.LeftHand
                        : VRCPlayerApi.TrackingDataType.RightHand
                ).position - head.position
            ).normalized;
        float flat = Mathf.Max(new Vector2(d.x, d.z).magnitude, 0.25f);
        if (weights.z > 0.5f)
        {
            if (d.y < 0.1f)
                return;
            Vector3 at = head.position + d * (58f / flat);
            at.y = Mathf.Clamp(at.y, 11f, 46f);
            nextPress = Time.time + 0.35f;
            SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Touch), at);
        }
        else if (wind > 0.5f && d.y < 0.5f)
        {
            nextPress = Time.time + 0.6f;
            Vector3 at = head.position + d * (3.2f / flat);
            at.y = Mathf.Max(at.y, 0.6f);
            SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Puff), at);
        }
    }

    [NetworkCallable]
    public void Touch(Vector3 at)
    {
        Launch(at, made);
    }

    [NetworkCallable]
    public void Puff(Vector3 at)
    {
        gustAt = new Vector4(at.x, at.z, 1f, 0f);
        gust = 1f;
        puffSound.transform.position = at;
        puffSound.PlayOneShot(puff, 0.5f);
        Say(4, at + Vector3.up * 0.4f, 0.42f);
    }

    void Launch(Vector3 at, int number)
    {
        int slot = -1;
        float oldest = 0f;
        for (int i = 0; i < 8; i++)
            if (ages[i] > oldest)
            {
                oldest = ages[i];
                slot = i;
            }
        if (slot < 0 || oldest < 2.2f)
            return;
        int pick = number % 6,
            kind = pick == 1 ? 1
            : pick == 3 ? 3
            : pick == 5 ? 2
            : 0;
        made++;
        ages[slot] = -0.95f;
        shellKind[slot] = kind;
        shellShapes[slot].sharedMesh = kinds[kind];
        echoShapes[slot].sharedMesh = kinds[kind];
        Transform s = shells[slot].transform;
        s.position = at;
        Vector3 face = at - new Vector3(0f, at.y, -6f);
        s.rotation = Quaternion.LookRotation(face);
        echoes[slot].transform.SetPositionAndRotation(at, s.rotation);
        block.Clear();
        block.SetFloat(idAge, -0.95f);
        block.SetFloat(idSeed, number % 97 + 1f);
        block.SetFloat(idHang, kind == 1 ? 1f : 0f);
        block.SetFloat(idShape, kind > 1 ? 1f : 0f);
        block.SetFloat(idGrey, 0.35f + 0.15f * (number % 4));
        shells[slot].SetPropertyBlock(block);
        echoes[slot].SetPropertyBlock(block);
        shells[slot].enabled = true;
        echoes[slot].enabled = true;
        booms[slot].transform.position = new Vector3(at.x, 2f, at.z);
        booms[slot].PlayOneShot(whistle, 0.25f);
        boomAt[slot] = 0.17f;
    }

    void Fireworks(float dt)
    {
        // now and then one goes up by itself, the same one for everybody
        double slotNow = System.Math.Floor(clock / 3.2);
        if (slotNow != lastSlot)
        {
            lastSlot = slotNow;
            if (set && weights.z > 0.9f)
            {
                int k = (int)(slotNow - System.Math.Floor(slotNow / 9973) * 9973);
                float a = Frac(k * 0.61803f),
                    b = Frac(k * 0.75488f);
                if (Frac(k * 0.4142f) < 0.8f)
                    Launch(new Vector3((a - 0.6f) * 46f, 17f + b * 11f, 52f), k);
            }
        }
        flash = Mathf.Max(0f, flash - dt * (0.6f + flash * 2.2f));
        for (int i = 0; i < 8; i++)
        {
            if (ages[i] > 8f)
                continue;
            float before = ages[i];
            ages[i] += dt;
            float now = ages[i];
            if (now > 4.6f)
            {
                ages[i] = 9f;
                shells[i].enabled = false;
                echoes[i].enabled = false;
                continue;
            }
            shells[i].GetPropertyBlock(block);
            block.SetFloat(idAge, now);
            shells[i].SetPropertyBlock(block);
            echoes[i].SetPropertyBlock(block);
            if (before < 0f && now >= 0f)
            {
                flash = 1f;
                flashAt = shells[i].transform.position;
                int k = shellKind[i];
                Say(
                    k == 3 ? 3
                        : k == 1 ? 2
                        : 1,
                    flashAt * 0.8f + new Vector3(5.5f, 1f, 0f),
                    k == 1 ? 2.8f : 4f
                );
            }
            if (before < boomAt[i] && now >= boomAt[i])
                booms[i]
                    .PlayOneShot(
                        shellKind[i] == 1 ? crackle : boom,
                        shellKind[i] == 1 ? 0.5f : 0.75f
                    );
        }
        VRCShader.SetGlobalVector(
            idFlash,
            new Vector4(flashAt.x, flashAt.y, flashAt.z, flash * weights.z * 0.5f)
        );
    }

    float Frac(float x)
    {
        return x - Mathf.Floor(x);
    }

    // ---- hand-lettered sounds
    void Say(int row, Vector3 at, float size)
    {
        int i = wordsMade++ % 6;
        wordAges[i] = 0f;
        words[i].transform.position = at;
        words[i].transform.localScale = Vector3.one * size;
        words[i].enabled = true;
        Word(i, row);
    }

    void Word(int i, int row)
    {
        block.Clear();
        block.SetFloat(idRow, row);
        block.SetFloat(idAge, wordAges[i]);
        words[i].SetPropertyBlock(block);
    }

    void Words(float dt)
    {
        for (int i = 0; i < 6; i++)
        {
            if (wordAges[i] > 8f)
                continue;
            wordAges[i] += dt;
            if (wordAges[i] > 1.6f)
            {
                wordAges[i] = 9f;
                words[i].enabled = false;
                continue;
            }
            words[i].GetPropertyBlock(block);
            block.SetFloat(idAge, wordAges[i]);
            words[i].SetPropertyBlock(block);
        }
    }

    // ---- the timetable
    public void Press(int key)
    {
        if (key == 5)
        {
            SendCustomNetworkEvent(NetworkEventTarget.All, nameof(Meow));
            return;
        }
        Networking.SetOwner(me, gameObject);
        if (key == 4)
            still = !still;
        else
            chosen = key == 3 ? -1 : key;
        RequestSerialization();
    }

    [NetworkCallable]
    public void Meow()
    {
        catSound.PlayOneShot(meow, 0.6f);
        Say(3, catHead.position + new Vector3(0f, 0.42f, 0f), 0.36f);
    }
}
