using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UdonSharp;
using UdonSharp.Compiler;
using UdonSharpEditor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Rendering;
using VRC.Core;
using VRC.Editor;
using VRC.SDK3.Components;
using VRC.SDKBase.Editor;
using VRC.SDKBase.Editor.BuildPipeline;

/// A manga page to walk around in: makes every asset and the scene from code, and builds the world file the desktop shortcuts open.
public static class WorldBuilder
{
    const string Root = "Assets/MangaWorld",
        Gen = Root + "/Gen",
        ScenePath = Root + "/MangaWorld.unity";
    internal const float TrackZ = -14f,
        StationX = 5f,
        Car = 11.6f,
        Wide = 2.95f;
    static readonly Vector2 GirlAt = new Vector2(3.1f, 3.2f);

    // ---- small tools
    static void Save(UnityEngine.Object o, string path)
    {
        AssetDatabase.DeleteAsset(path);
        AssetDatabase.CreateAsset(o, path);
    }

    static Mesh Keep(Mesh m)
    {
        Save(m, Gen + "/" + m.name + ".asset");
        return m;
    }

    static T Load<T>(string path)
        where T : UnityEngine.Object
    {
        T o = AssetDatabase.LoadAssetAtPath<T>(Root + "/" + path);
        if (o == null)
            throw new InvalidOperationException("Missing " + path);
        return o;
    }

    static Material Mat(string name, string shader, Action<Material> set = null)
    {
        Shader s = Shader.Find("MangaWorld/" + shader);
        if (s == null)
            throw new InvalidOperationException("No shader " + shader);
        Material m = new Material(s) { name = name };
        set?.Invoke(m);
        Save(m, Gen + "/" + name + ".mat");
        return m;
    }

    internal static Vector3 U(float x, float y, float z) => new Vector3(x, y, -z); // x to the right, y up, z towards you

    static GameObject Node(string name, Transform parent, Vector3 at = default, float yaw = 0f)
    {
        GameObject g = new GameObject(name);
        g.transform.SetParent(parent, false);
        g.transform.localPosition = at;
        g.transform.localRotation = Quaternion.Euler(0f, yaw, 0f);
        return g;
    }

    static GameObject Thing(
        string name,
        Transform parent,
        Mesh mesh,
        Material mat,
        Vector3 at = default,
        float yaw = 0f
    )
    {
        GameObject g = Node(name, parent, at, yaw);
        g.AddComponent<MeshFilter>().sharedMesh = mesh;
        MeshRenderer r = g.AddComponent<MeshRenderer>();
        r.sharedMaterial = mat;
        r.shadowCastingMode = ShadowCastingMode.Off;
        r.receiveShadows = false;
        r.lightProbeUsage = LightProbeUsage.Off;
        r.reflectionProbeUsage = ReflectionProbeUsage.Off;
        return g;
    }

    static void Wall(Transform parent, float x, float y, float z, float w, float h, float l)
    {
        BoxCollider c = Node("Wall", parent, U(x + w / 2f, y + h / 2f, z + l / 2f))
            .AddComponent<BoxCollider>();
        c.size = new Vector3(w, h, l);
    }

    static AudioSource Sound(
        GameObject g,
        string clip,
        bool loop,
        float volume,
        float near,
        float far
    )
    {
        AudioSource s = g.AddComponent<AudioSource>();
        s.clip = clip == null ? null : Load<AudioClip>("Sounds/" + clip + ".wav");
        s.loop = loop;
        s.playOnAwake = loop;
        s.volume = volume;
        s.dopplerLevel = 0f;
        s.minDistance = near;
        s.maxDistance = far;
        s.spatialBlend = far > 0f ? 1f : 0f;
        VRCSpatialAudioSource v = g.AddComponent<VRCSpatialAudioSource>();
        v.EnableSpatialization = far > 0f;
        v.Gain = far > 0f ? 4f : 0f;
        v.Near = near;
        v.Far = Mathf.Max(far, 1f);
        v.UseAudioSourceVolumeCurve = false;
        return s;
    }

    static void Press(GameObject g, Line line, int key, string text)
    {
        Key k = g.AddUdonSharpComponent<Key>();
        k.line = line;
        k.key = key;
        VRC.Udon.UdonBehaviour u = UdonSharpEditorUtility.GetBackingUdonBehaviour(k);
        u.interactText = text;
        u.proximity = 5f;
        UdonSharpEditorUtility.CopyProxyToUdon(k);
    }

    static Mesh Plane(string name, float w, float h)
    {
        Mesh m = new Mesh { name = name };
        m.vertices = new[]
        {
            new Vector3(-w / 2f, -h / 2f, 0f),
            new Vector3(-w / 2f, h / 2f, 0f),
            new Vector3(w / 2f, h / 2f, 0f),
            new Vector3(w / 2f, -h / 2f, 0f),
        };
        m.uv = new[] { new Vector2(0, 0), new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0) };
        m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        m.RecalculateNormals();
        m.RecalculateBounds();
        return m;
    }

    static void Programs()
    {
        foreach (string s in new[] { "Line", "Key", "Seat" })
        {
            string path = Root + "/Scripts/" + s + ".asset";
            if (File.Exists(path))
                continue;
            UdonSharpProgramAsset program =
                ScriptableObject.CreateInstance<UdonSharpProgramAsset>();
            program.sourceCsScript = Load<MonoScript>("Scripts/" + s + ".cs");
            program.ScriptVersion = UdonSharpProgramVersion.CurrentVersion;
            AssetDatabase.CreateAsset(program, path);
        }
        AssetDatabase.SaveAssets();
        UdonSharpCompilerV1.CompileSync(new UdonSharpCompileOptions());
        if (UdonSharpProgramAsset.AnyUdonSharpScriptHasError())
            throw new InvalidOperationException(
                "UdonSharp compile failed. Let Unity finish importing, then try again."
            );
    }

    static float Smooth(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    /// Height of the hill, the same formula as Ground.cginc.
    public static float Ground(float x, float z)
    {
        float g =
            (1f + 0.34f * Smooth(-5f, 3f, x) + 0.1f * Mathf.Sin(x * 0.7f + 1f))
                * Smooth(-3.6f, 2.4f, z)
            - 0.3f * Smooth(4f, 10f, z);
        g += 0.55f * Mathf.Exp(-((x + 8f) * (x + 8f) + (z - 16f) * (z - 16f)) / 40f);
        float r = Mathf.Pow(
            Mathf.Pow(Mathf.Abs(x / 25f), 4f) + Mathf.Pow(Mathf.Abs((z - 7f) / 17f), 4f),
            0.25f
        );
        return g * (1f - Smooth(0.68f, 1f, r)) - 0.12f;
    }

    // ---- railway, station, train
    static Mesh Railway()
    {
        Solid m = new Solid();
        const float P = 13f,
            half = 560f;
        float z = TrackZ - 1.9f;
        for (float x = -half; x < half; x += 20f)
            m.Box(x, 0.05f, TrackZ - 1.3f, 20f, 0.2f, 2.6f, "#8a8794");
        for (float x = -half; x < half; x += Mathf.Abs(x) < 90f ? 0.75f : 1.5f)
            m.Box(x, 0.2f, TrackZ - 1.15f, 0.26f, 0.1f, 2.3f, "#6b5a57");
        foreach (float o in new[] { -0.72f, 0.66f })
            for (float x = -half; x < half; x += 20f)
                m.Box(x, 0.3f, TrackZ + o, 20f, 0.13f, 0.07f, "#c9ced9");
        for (int i = -42; i <= 42; i++)
        {
            float x = i * P + 2f;
            const string pole = "#7d8597";
            m.Box(x - 0.11f, 0f, z, 0.22f, 7.1f, 0.22f, pole);
            m.Box(x - 0.06f, 5.9f, z, 0.12f, 0.12f, 2.2f, pole);
            m.Box(x - 0.8f, 6.7f, z + 0.05f, 1.6f, 0.1f, 0.1f, pole);
            foreach (float o in new[] { -0.7f, 0f, 0.62f })
                m.Box(x + o, 6.8f, z + 0.05f, 0.08f, 0.18f, 0.08f, "#eef3f8");
            foreach (
                float[] w in new[]
                {
                    new[] { 5.95f, 1.95f, 60f },
                    new[] { 6.98f, 0.1f, 9f },
                    new[] { 6.98f, 0.1f, 10.5f },
                }
            ) // true catenaries
            {
                int n = Mathf.Abs(i) < 8 ? 14 : 5;
                Vector3 At(float s) =>
                    new Vector3(
                        x + s * P,
                        w[0]
                            + w[2]
                                * (
                                    (float)Math.Cosh((s - 0.5f) * P / w[2])
                                    - (float)Math.Cosh(P / 2f / w[2])
                                ),
                        z + w[1]
                    );
                for (int k = 0; k < n; k++)
                    m.Beam(At(k / (float)n), At((k + 1f) / n), 0.027f, 0f, true);
            }
        }
        return Keep(m.Build("Railway"));
    }

    static Mesh Station(Transform walls)
    {
        Solid m = new Solid();
        float X = StationX,
            z = TrackZ + 1.75f;
        void B(float x, float y, float zz, float w, float h, float l, string c, float e = 0f) =>
            m.Box(X + x, y, zz, w, h, l, c, e);
        B(0, 0.95f, z, 11, 0.28f, 2.3f, "#d9d5d0");
        B(0, 1.23f, z + 0.12f, 11, 0.012f, 0.3f, "#ffd23c");
        for (float x = 0.4f; x < 11f; x += 2f)
            foreach (float o in new[] { 0.25f, 1.85f })
                B(x, -0.3f, z + o, 0.24f, 1.25f, 0.24f, "#8f8d97");
        foreach (float x in new[] { 3.1f, 7.7f })
        foreach (float o in new[] { 0.5f, 1.7f })
            B(x, 1.23f, z + o, 0.13f, 2.47f, 0.13f, "#5b6b7a");
        B(2.6f, 3.7f, z + 0.1f, 5.8f, 0.13f, 2.1f, "#2f6f7e");
        B(2.6f, 3.83f, z + 0.5f, 5.8f, 0.12f, 1.3f, "#3d8594");
        B(3.24f, 1.23f, z + 0.45f, 4.45f, 1.25f, 0.07f, "#e9e3d6");
        B(3.6f, 1.62f, z + 0.75f, 3.1f, 0.09f, 0.45f, "#b5703d");
        foreach (float x in new[] { 3.8f, 6.3f })
            B(x, 1.23f, z + 0.85f, 0.1f, 0.39f, 0.3f, "#5b6b7a");
        B(3.4f, 3.55f, z + 1f, 4f, 0.07f, 0.14f, "#fff2c4", 1f);
        B(8.5f, 1.23f, z + 0.6f, 0.95f, 1.85f, 0.75f, "#f4f6fa");
        B(8.58f, 2.05f, z + 1.36f, 0.79f, 0.9f, 0.012f, "#bfeaff", 1f);
        string[] cans = { "#ff5a4a", "#ffd23c", "#3fc27c", "#4aa3ff", "#ff9ad0", "#ffffff" };
        for (int i = 0; i < 6; i++)
            foreach (int r in new[] { 0, 1 })
                B(
                    8.64f + i * 0.12f,
                    2.16f + r * 0.4f,
                    z + 1.375f,
                    0.075f,
                    0.26f,
                    0.012f,
                    cans[i],
                    1f
                );
        B(8.62f, 1.4f, z + 1.36f, 0.7f, 0.16f, 0.012f, "#39405c");
        foreach (float x in new[] { 0.9f, 2.1f })
            B(x, 1.23f, z + 1.5f, 0.08f, 1.55f, 0.08f, "#5b6b7a");
        B(0.72f, 2.05f, z + 1.585f, 1.64f, 0.85f, 0.05f, "#ffffff", 0.5f);
        B(0.72f, 2.24f, z + 1.64f, 1.64f, 0.14f, 0.01f, "#14131a", 0.6f);
        B(1.45f, 2.24f, z + 1.655f, 0.16f, 0.14f, 0.01f, "#ffffff", 0.6f);
        B(10.3f, 1.23f, z + 1.2f, 0.1f, 3.17f, 0.1f, "#5b6b7a");
        B(9.9f, 4.4f, z + 1.1f, 0.6f, 0.1f, 0.3f, "#5b6b7a");
        B(9.93f, 4.33f, z + 1.12f, 0.54f, 0.06f, 0.26f, "#fff0b8", 1f);
        Wall(walls, X, -0.2f, z, 11f, 1.43f, 2.3f);
        Wall(walls, X + 3.24f, 1.23f, z + 0.45f, 4.45f, 1.25f, 0.07f);
        Wall(walls, X + 3.6f, 1.23f, z + 0.75f, 3.1f, 0.48f, 0.45f);
        Wall(walls, X + 8.5f, 1.23f, z + 0.6f, 0.95f, 1.85f, 0.75f);
        // steps out of the water, and a boardwalk to the hill
        for (int i = 0; i < 4; i++)
        {
            B(-0.45f * (i + 1), -0.3f, z + 0.35f, 0.45f, 1.53f - 0.27f * (i + 1), 1.6f, "#b9b5b0");
            Wall(
                walls,
                X - 0.45f * (i + 1),
                -0.3f,
                z + 0.35f,
                0.45f,
                1.53f - 0.27f * (i + 1),
                1.6f
            );
        }
        float z0 = 0.6f,
            z1 = z + 2.3f,
            y0 = Ground(13f, z0) + 0.06f,
            len = z0 - z1;
        float Y(float q) => Mathf.Lerp(y0, 1.2f, (z0 - q) / len);
        System.Random r2 = new System.Random(2);
        for (float q = z0; q > z1 + 0.05f; q -= 0.3f)
            m.Box(
                13f - 0.8f + (float)r2.NextDouble() * 0.06f,
                Y(q) - 0.05f,
                q - 0.27f,
                1.56f,
                0.06f,
                0.26f,
                r2.Next(3) == 0 ? "#a08f7d" : "#c9b9a4"
            );
        for (float q = z0 - 1.2f; q > z1; q -= 2.4f)
            foreach (float o in new[] { -0.72f, 0.6f })
                m.Box(13f + o, -0.3f, q - 0.12f, 0.12f, Y(q) + 0.24f, 0.12f, "#6b5a57");
        GameObject walk = Node("Boardwalk", walls, U(13f, (y0 + 1.2f) / 2f - 0.1f, (z0 + z1) / 2f));
        walk.transform.localRotation = Quaternion.Euler(
            -Mathf.Atan2(1.2f - y0, len) * Mathf.Rad2Deg,
            0f,
            0f
        );
        walk.AddComponent<BoxCollider>().size = new Vector3(1.6f, 0.2f, len + 0.1f);
        return Keep(m.Build("Station"));
    }

    static Mesh Train(out Mesh leavesA, out Mesh leavesB)
    {
        Solid m = new Solid(),
            da = new Solid(),
            db = new Solid();
        float z = TrackZ - 1.3f,
            w = Wide,
            front = z + w;
        const float cream = 0.95f,
            teal = 0.42f,
            frame = 0.52f,
            T = 0.06f,
            lit = 0.8f;
        for (int c = 0; c < 3; c++)
        {
            float x = c * (Car + 0.5f);
            m.Box(x + 0.25f, 0.55f, z + 0.25f, Car - 0.5f, 0.45f, w - 0.5f, "#3b4055");
            foreach (float b in new[] { 1.4f, Car - 3.2f })
            {
                m.Box(x + b, 0.42f, z + 0.2f, 1.8f, 0.45f, w - 0.4f, "#262a3b");
                foreach (float o in new[] { 0.15f, 1.15f })
                    m.Box(x + b + o, 0.36f, z + w - 0.3f, 0.5f, 0.5f, 0.08f, "#4d536b");
            }
            m.Box(x, 1.0f, z, Car, 0.23f, w, 0.35f); // floor
            m.Box(x, 3.42f, z, Car, 0.06f, w, cream);
            m.Box(x + 0.12f, 3.48f, z + 0.16f, Car - 0.24f, 0.13f, w - 0.32f, "#b9c2d0");
            m.Box(x + 0.3f, 3.61f, z + 0.45f, Car - 0.6f, 0.08f, w - 0.9f, "#a3adbf");
            foreach (float a in new[] { 2.5f, 7f })
                m.Box(x + a, 3.69f, z + 0.6f, 1.9f, 0.26f, 1.4f, "#8e99ad");
            m.Box(x + T, 3.405f, z + T, Car - T * 2f, 0.012f, w - T * 2f, 0.9f, 0.55f);
            m.Box(x + 0.6f, 3.36f, z + w / 2f - 0.12f, Car - 1.2f, 0.04f, 0.24f, 1f, 1f); // ceiling and its lamp
            for (int s = 0; s < 2; s++) // the two sides: outside skin and lit lining, with real windows
            {
                float outer = s == 0 ? front - T : z,
                    inner = s == 0 ? front - T - 0.02f : z + T,
                    proud = s == 0 ? front : z - 0.012f;
                void Skin(float a, float b, float y, float Y, float g)
                {
                    m.Box(x + a, y, outer, b - a, Y - y, T, g);
                    m.Box(x + a, y, inner, b - a, Y - y, 0.02f, g > 0.9f ? 0.96f : 0.6f, lit);
                }
                float[] doors = s == 0 ? new[] { 0.55f + 1.53f, 0.55f + 1.53f * 5f } : new float[0];
                List<float> cuts = new List<float> { 0f };
                foreach (float d in doors)
                {
                    cuts.Add(d);
                    cuts.Add(d + 1.12f);
                }
                cuts.Add(Car);
                for (int i = 0; i < cuts.Count; i += 2)
                {
                    float a = cuts[i],
                        b = cuts[i + 1];
                    Skin(a, b, 1.23f, 1.97f, teal);
                    m.Box(x + a, 1.9f, proud, b - a, 0.1f, 0.012f, "#14131a");
                    Skin(a, b, 1.97f, 2.08f, cream);
                    Skin(a, b, 3.03f, 3.42f, cream);
                    float at = a;
                    for (int k = 0; k < 7; k++)
                    {
                        float q = 0.55f + 1.53f * k;
                        if (q < a || q + 1.15f > b + 0.01f)
                            continue;
                        Skin(at, q, 2.08f, 3.03f, cream);
                        m.Box(x + q + 0.555f, 2.08f, outer + 0.015f, 0.035f, 0.95f, 0.03f, frame);
                        at = q + 1.15f;
                    }
                    Skin(at, b, 2.08f, 3.03f, cream);
                }
                foreach (float d in doors)
                {
                    Skin(d, d + 1.12f, 3.23f, 3.42f, cream);
                    foreach (Solid leaf in new[] { da, db })
                    {
                        float q = x + d + (leaf == da ? 0f : 0.56f);
                        leaf.Box(q, 1.24f, front + 0.012f, 0.56f, 0.86f, 0.03f, "#e7dcc2");
                        leaf.Box(q, 3.0f, front + 0.012f, 0.56f, 0.24f, 0.03f, "#e7dcc2");
                        leaf.Box(q, 2.1f, front + 0.012f, 0.1f, 0.9f, 0.03f, "#e7dcc2");
                        leaf.Box(q + 0.46f, 2.1f, front + 0.012f, 0.1f, 0.9f, 0.03f, "#e7dcc2");
                    }
                }
                float seat = s == 0 ? front - T - 0.52f : z + T + 0.02f;
                m.Box(x + 3.4f, 1.23f, seat, 4.6f, 0.3f, 0.5f, 0.3f);
                m.Box(x + 3.4f, 1.53f, seat, 4.6f, 0.14f, 0.5f, 0.62f, 0.3f);
                m.Box(x + 3.4f, 1.67f, s == 0 ? seat + 0.4f : seat, 4.6f, 0.4f, 0.1f, 0.62f, 0.3f);
                float rod = z + w / 2f + (s == 0 ? 0.62f : -0.62f);
                m.Box(x + 2f, 3.24f, rod - 0.015f, 7.6f, 0.03f, 0.03f, 0.75f, 0.5f);
                for (float q = 2.4f; q < 9.5f; q += 0.65f)
                {
                    m.Box(x + q - 0.012f, 3.11f, rod - 0.012f, 0.024f, 0.14f, 0.024f, 0.9f, 0.5f);
                    foreach (float o in new[] { -0.07f, 0.045f })
                        m.Box(x + q + o, 2.99f, rod - 0.012f, 0.025f, 0.13f, 0.024f, 0.3f);
                    m.Box(x + q - 0.07f, 2.97f, rod - 0.012f, 0.14f, 0.025f, 0.024f, 0.3f);
                }
            }
            for (int s = 0; s < 2; s++) // the ends, with a way through between cars
            {
                bool closed = c == 0 && s == 0 || c == 2 && s == 1;
                float ex = s == 0 ? x : x + Car - T,
                    mid = z + w / 2f,
                    ix = s == 0 ? x + T : x + Car - T - 0.02f;
                foreach (
                    float[] e in new[]
                    {
                        new[] { z + T, mid - 0.5f },
                        new[] { mid + 0.5f, front - T },
                    }
                )
                {
                    m.Box(ex, 1.23f, e[0], T, 0.74f, e[1] - e[0], teal);
                    m.Box(ex, 1.97f, e[0], T, 1.45f, e[1] - e[0], cream);
                    m.Box(ix, 1.23f, e[0], 0.02f, 2.19f, e[1] - e[0], 0.96f, lit);
                }
                m.Box(ex, 3.25f, mid - 0.5f, T, 0.17f, 1f, cream);
                if (closed)
                {
                    m.Box(ex, 1.23f, mid - 0.5f, T, 0.82f, 1f, teal);
                    m.Box(ix, 1.23f, mid - 0.5f, 0.02f, 0.82f, 1f, 0.6f, lit);
                    m.Box(ex, 2.05f, mid - 0.02f, T, 1.2f, 0.04f, frame);
                }
            }
            if (c < 2)
            {
                float g = x + Car;
                m.Box(g, 1.1f, z + w / 2f - 0.6f, 0.5f, 0.13f, 1.2f, 0.2f);
                m.Box(g, 3.25f, z + w / 2f - 0.6f, 0.5f, 0.1f, 1.2f, 0.17f);
                m.Box(g, 1.23f, z + w / 2f - 0.6f, 0.5f, 2.02f, 0.08f, 0.17f);
                m.Box(g, 1.23f, z + w / 2f + 0.52f, 0.5f, 2.02f, 0.08f, 0.17f);
            }
        }
        float L = 3f * Car + 1f;
        foreach (float o in new[] { 0.25f, w - 0.55f })
        {
            m.Box(-0.04f, 1.3f, z + o, 0.04f, 0.22f, 0.3f, 0.97f, 1f);
            m.Box(L, 1.3f, z + o, 0.04f, 0.2f, 0.3f, 0.6f, 1f);
        }
        m.Box(Car + 3f, 3.95f, z + 0.95f, 1.1f, 0.06f, 1f, "#40465c");
        m.Box(Car + 3.5f, 3.95f, z + 1.42f, 0.06f, 1.9f, 0.06f, "#40465c");
        m.Box(Car + 3.1f, 5.82f, z + 0.65f, 0.9f, 0.05f, 1.6f, "#40465c");
        leavesA = Keep(da.Build("Doors A"));
        leavesB = Keep(db.Build("Doors B"));
        return Keep(m.Build("Train"));
    }

    // ---- the girl and the cat, from outlines
    static Mesh Girl()
    {
        Body b = new Body();
        const float skin = 1f,
            skinS = 0.82f,
            dress = 1f,
            dressS = 0.77f,
            hair = 0.455f,
            hairS = 0.3f,
            ink = 0.05f,
            hat = 1f,
            hatS = 0.71f,
            ribbon = 0.09f;
        Vector2 Low(Vector2 p) => new Vector2(p.x * 1.08f, p.y * 0.785f);
        Vector2 Up(Vector2 p) => new Vector2(p.x * 1.55f, 1.07f + (p.y - 1.38f) * 1.5f);
        foreach (int s in new[] { -1, 1 })
        {
            b.Sweep(
                new[]
                {
                    new Vector3(s * 0.055f, 0.36f, 0f),
                    new Vector3(s * 0.055f, 0.2f, 0.004f),
                    new Vector3(s * 0.05f, 0.04f, 0f),
                },
                q => Vector2.one * Mathf.Lerp(0.042f, 0.029f, q),
                Vector3.right,
                skin,
                skinS
            );
            b.Ball(
                new Vector3(s * 0.052f, 0.032f, -0.03f),
                new Vector3(0.042f, 0.036f, 0.075f),
                0.2f,
                ink
            );
        }
        b.Loft(
            Body.Path(
                "M-13.5 130 C-9 134 -5 134.5 0 133 C5 134.5 9 134 13.5 130 C14.5 122 13 114 11.6 108 C10.8 104 10.8 101 11.4 98 L-11.4 98 C-10.8 101 -10.8 104 -11.6 108 C-13 114 -14.5 122 -13.5 130Z"
            ),
            Low,
            0.62f,
            dress,
            dressS
        );
        b.Stack(
            4,
            14,
            w => new Vector3(0f, 1.0f + w * 0.13f, 0f),
            w => Vector2.one * 0.05f,
            skin,
            0.7f
        );
        b.Stack(
            5,
            28,
            w => new Vector3(0f, Mathf.Lerp(0.765f, 0.815f, w), 0f),
            w => new Vector2(0.131f, 0.086f),
            0.2f,
            ribbon
        );
        // the skirt: pleats that open towards the hem
        b.Sheet(
            88,
            14,
            true,
            (a, h) =>
            {
                float q = a * Mathf.PI * 2f,
                    r =
                        Mathf.Lerp(0.122f, 0.3f, Mathf.Pow(h, 0.8f))
                        + 0.02f * h * Mathf.Sin(q * 11f),
                    d =
                        Mathf.Lerp(0.076f, 0.255f, Mathf.Pow(h, 0.8f))
                        + 0.02f * h * Mathf.Sin(q * 11f);
                return new Vector3(
                    Mathf.Cos(q) * r,
                    Mathf.Lerp(0.8f, 0.31f, h) - 0.012f * h * Mathf.Cos(q * 11f),
                    Mathf.Sin(q) * d
                );
            },
            null,
            dress,
            dressS,
            0.42f,
            0.5f,
            a => Mathf.Sin(a * 6.283f) * 0.5f
        );
        // left arm hangs, right hand holds the hat
        b.Sweep(
            new[]
            {
                new Vector3(-0.135f, 1.0f, 0f),
                new Vector3(-0.185f, 0.9f, 0f),
                new Vector3(-0.205f, 0.76f, -0.02f),
                new Vector3(-0.2f, 0.62f, -0.05f),
            },
            q => Vector2.one * Mathf.Lerp(0.032f, 0.021f, q),
            Vector3.right,
            skin,
            skinS
        );
        b.Ball(
            new Vector3(-0.2f, 0.595f, -0.055f),
            new Vector3(0.024f, 0.034f, 0.027f),
            skin,
            skinS
        );
        b.Sweep(
            new[]
            {
                new Vector3(0.13f, 1.0f, 0f),
                new Vector3(0.27f, 1.0f, -0.01f),
                new Vector3(0.375f, 1.07f, -0.02f),
                new Vector3(0.38f, 1.17f, -0.02f),
                new Vector3(0.35f, 1.29f, -0.02f),
            },
            q => Vector2.one * Mathf.Lerp(0.033f, 0.021f, q),
            Vector3.forward,
            skin,
            skinS
        );
        b.Ball(
            new Vector3(0.345f, 1.315f, -0.02f),
            new Vector3(0.028f, 0.034f, 0.024f),
            skin,
            skinS
        );
        b.Ball(
            new Vector3(-0.158f, 0.985f, 0f),
            new Vector3(0.062f, 0.062f, 0.062f),
            dress,
            dressS
        );
        b.Ball(new Vector3(0.17f, 0.995f, 0f), new Vector3(0.075f, 0.058f, 0.062f), dress, dressS);
        // head and face: she looks out to sea
        b.Loft(
            Body.Path(
                "M0 168 C9 168 13 161 12.6 152 C12.3 144 7.5 139 0 139 C-7.5 139 -12.3 144 -12.6 152 C-13 161 -9 168 0 168Z"
            ),
            Up,
            0.93f,
            skin,
            0.93f,
            20
        );
        float Front(float x, float y)
        {
            float hy = (y - 1.3f) / 0.225f,
                k = 1f - x * x / (0.195f * 0.195f) - hy * hy;
            return -0.182f * Mathf.Sqrt(Mathf.Max(k, 0f));
        }
        foreach (int s in new[] { -1, 1 })
        {
            float x = s * 0.078f;
            b.Ball(
                new Vector3(x, 1.215f, Front(x, 1.215f) + 0.002f),
                new Vector3(0.024f, 0.036f, 0.008f),
                ink,
                ink,
                8
            );
            b.Ball(
                new Vector3(x - 0.007f, 1.227f, Front(x, 1.227f) - 0.006f),
                new Vector3(0.008f, 0.01f, 0.004f),
                1f,
                1f,
                6
            );
        }
        b.Ball(
            new Vector3(0f, 1.145f, Front(0f, 1.145f) + 0.001f),
            new Vector3(0.015f, 0.006f, 0.005f),
            ink,
            ink,
            6
        );
        // hair: a cap with the face left open, a fringe, and locks down the back
        Vector3 Cap(float a, float h)
        {
            float q = a * Mathf.PI * 2f,
                e = Mathf.Lerp(1.35f, -0.62f, h);
            return new Vector3(
                Mathf.Sin(q) * Mathf.Cos(e) * 0.214f,
                1.3f + Mathf.Sin(e) * 0.24f,
                Mathf.Cos(q) * Mathf.Cos(e) * 0.206f
            );
        }
        b.Sheet(48, 16, true, Cap, (a, h) => Mathf.Abs(a - 0.5f) > 0.19f || h < 0.42f, hair, hairS);
        for (int i = 0; i < 7; i++)
        {
            float q = Mathf.PI + (i - 3) * 0.31f;
            Vector3 d = new Vector3(Mathf.Sin(q), 0f, Mathf.Cos(q)),
                side = new Vector3(d.z, 0f, -d.x);
            float drop = 1.265f - 0.05f * Mathf.Abs(i - 3) / 3f - 0.012f * (i % 2);
            b.Sweep(
                new[]
                {
                    new Vector3(d.x * 0.17f, 1.42f, d.z * 0.165f),
                    new Vector3(d.x * 0.212f, 1.345f, d.z * 0.205f),
                    new Vector3(d.x * 0.205f, drop, d.z * 0.2f) + side * 0.012f,
                },
                s => new Vector2(
                    0.036f * (1f - Mathf.Pow(s, 3f)) + 0.002f,
                    0.012f * (1f - s * s) + 0.002f
                ),
                side,
                hair,
                hairS,
                0.12f,
                i,
                8,
                8,
                0.3f
            );
        }
        for (int i = 0; i < 13; i++)
        {
            float k = (i - 6) / 6f,
                q = k * 1.95f;
            Vector3 d = new Vector3(Mathf.Sin(q), 0f, Mathf.Cos(q)),
                side = new Vector3(d.z, 0f, -d.x);
            float end = 0.5f + 0.16f * k * k + 0.05f * (i % 2),
                r = i % 2 == 0 ? 0f : 0.012f;
            b.Sweep(
                new[]
                {
                    d * 0.18f + Vector3.up * 1.36f,
                    d * (0.215f + r) + Vector3.up * 1.2f,
                    d * (0.2f + r) + Vector3.up * 1.0f,
                    d * (0.205f + r) + Vector3.up * 0.78f,
                    d * (0.235f + r) + Vector3.up * end,
                },
                s => new Vector2(
                    0.062f * Mathf.Pow(1f - Mathf.Pow(s, 3.2f), 0.9f) + 0.002f,
                    0.026f * (1f - s * s) + 0.002f
                ),
                side,
                hair,
                hairS,
                0.55f,
                k * 1.2f,
                20,
                10,
                0.16f
            );
        }
        // the hat, tilted the way she holds it
        Vector3 Tilt(Vector3 p) =>
            new Vector3(p.x, 1.352f + p.y + p.x * 0.085f - p.z * 0.06f, p.z + 0.01f);
        Vector3 Brim(float a, float y, float r)
        {
            float q = a * Mathf.PI * 2f;
            return Tilt(
                new Vector3(
                    Mathf.Cos(q) * r * 1.05f,
                    y - 0.45f * r * r + 0.016f * Mathf.Sin(q * 2f + 0.7f) * r / 0.44f,
                    Mathf.Sin(q) * r
                )
            );
        }
        b.Sheet(
            56,
            12,
            true,
            (a, h) =>
                h < 0.5f
                    ? Brim(a, 0.012f, Mathf.Lerp(0.15f, 0.435f, h * 2f))
                    : Brim(a, -0.006f, Mathf.Lerp(0.435f, 0.15f, h * 2f - 1f)),
            null,
            hat,
            hatS
        );
        b.Stack(
            14,
            32,
            w => Tilt(new Vector3(0f, 0.262f * Mathf.Sin(w * 1.5f), 0f)),
            w => Vector2.one * (0.224f * Mathf.Pow(Mathf.Max(Mathf.Cos(w * 1.53f), 0.02f), 0.55f)),
            hat,
            hatS
        );
        b.Stack(
            4,
            32,
            w => Tilt(new Vector3(0f, 0.004f + 0.062f * w, 0f)),
            w => Vector2.one * (0.23f - 0.003f * w),
            0.16f,
            ribbon
        );
        for (int s = -1; s <= 1; s += 2)
            b.Sweep(
                new[]
                {
                    new Vector3(-0.2f, 1.36f, 0.1f),
                    new Vector3(-0.3f, 1.35f, 0.16f),
                    new Vector3(-0.42f, 1.3f - s * 0.03f, 0.2f),
                    new Vector3(-0.56f, 1.25f - s * 0.06f, 0.22f),
                },
                q => new Vector2(0.014f + 0.016f * q, 0.004f),
                Vector3.up,
                0.16f,
                ribbon,
                0.8f,
                s * 1.5f,
                16,
                6
            );
        b.Ball(
            new Vector3(-0.205f, 1.37f, 0.105f),
            new Vector3(0.03f, 0.024f, 0.03f),
            0.16f,
            ribbon,
            8
        );
        return Keep(b.Build("Girl"));
    }

    static void Cat(out Mesh body, out Mesh head, out Mesh stone)
    {
        const float a = 0.16f,
            c = 0.06f;
        Vector2 Big(Vector2 p) => new Vector2(p.x * 1.45f, p.y * 1.3f);
        Body s = new Body(),
            b = new Body(),
            h = new Body();
        s.Loft(
            Body.Path("M-24 -9 C-27 12 -23 27 -15 33 C-6 38 10 38 17 33 C26 27 27 12 24 -9Z"),
            Big,
            0.86f,
            0.84f,
            0.5f,
            16
        );
        stone = Keep(s.Build("Stone"));
        b.Loft(
            Body.Path(
                "M-8 0 C-13 2 -13.5 10 -11 17 C-9.4 22 -7.6 25 -6.8 28 L6.8 28 C7.6 25 9.4 22 11 17 C13.5 10 13 2 8 0Z"
            ),
            Big,
            0.95f,
            a,
            c
        );
        foreach (int k in new[] { -1, 1 })
        {
            b.Sweep(
                new[]
                {
                    new Vector3(k * 0.06f, 0.24f, -0.1f),
                    new Vector3(k * 0.06f, 0.1f, -0.15f),
                    new Vector3(k * 0.06f, 0.02f, -0.155f),
                },
                q => Vector2.one * 0.035f,
                Vector3.right,
                a,
                c
            );
            b.Ball(
                new Vector3(k * 0.06f, 0.025f, -0.175f),
                new Vector3(0.04f, 0.028f, 0.05f),
                a,
                c,
                8
            );
        }
        b.Sweep(
            new[]
            {
                new Vector3(0.1f, 0.05f, 0.12f),
                new Vector3(0.25f, 0.02f, 0.2f),
                new Vector3(0.38f, 0.1f, 0.22f),
                new Vector3(0.42f, 0.25f, 0.2f),
                new Vector3(0.36f, 0.37f, 0.19f),
                new Vector3(0.4f, 0.46f, 0.18f),
            },
            q => Vector2.one * 0.03f * (1f - 0.35f * q),
            Vector3.forward,
            a,
            c,
            0.75f,
            2f,
            22,
            10
        );
        body = Keep(b.Build("Cat"));
        // the origin of the head is the neck, so it can turn
        h.Ball(new Vector3(0f, 0.09f, -0.01f), new Vector3(0.122f, 0.108f, 0.108f), a, c, 16);
        foreach (int k in new[] { -1, 1 })
        {
            h.Stack(
                6,
                10,
                w => new Vector3(k * (0.07f + 0.016f * w), 0.15f + 0.1f * w, 0f),
                w => new Vector2(0.044f, 0.024f) * (1.02f - w),
                a,
                c
            );
            h.Ball(
                new Vector3(k * 0.05f, 0.1f, -0.102f),
                new Vector3(0.029f, 0.027f, 0.014f),
                1f,
                1f,
                10
            );
            h.Ball(
                new Vector3(k * 0.05f, 0.1f, -0.114f),
                new Vector3(0.007f, 0.021f, 0.005f),
                c,
                c,
                8
            );
            for (int q = 0; q < 2; q++)
                h.Sweep(
                    new[]
                    {
                        new Vector3(k * 0.04f, 0.06f - q * 0.012f, -0.108f),
                        new Vector3(k * 0.11f, 0.066f - q * 0.03f, -0.12f),
                        new Vector3(k * 0.17f, 0.058f - q * 0.045f, -0.105f),
                    },
                    w => Vector2.one * 0.0018f,
                    Vector3.up,
                    0.9f,
                    0.9f,
                    0f,
                    0f,
                    6,
                    5
                );
        }
        h.Ball(
            new Vector3(0f, 0.066f, -0.116f),
            new Vector3(0.011f, 0.008f, 0.006f),
            0.92f,
            0.92f,
            6
        );
        head = Keep(h.Build("Cat head"));
    }

    // ---- the meadow
    static void Meadow(Transform parent, Line line)
    {
        List<Vector3> v = new List<Vector3>();
        List<int> t = new List<int>();
        const int nx = 110,
            nz = 72; // finer than the waves of the shore
        for (int j = 0; j <= nz; j++)
        for (int i = 0; i <= nx; i++)
        {
            float x = -27.5f + i * 0.5f,
                z = -11f + j * 0.5f;
            v.Add(U(x, Ground(x, z), z));
        }
        for (int j = 0; j < nz; j++)
        for (int i = 0; i < nx; i++)
        {
            int a = j * (nx + 1) + i,
                b = a + nx + 1;
            t.AddRange(new[] { a, a + 1, b + 1, a, b + 1, b });
        }
        Mesh hill = new Mesh { name = "Hill" };
        hill.SetVertices(v);
        hill.SetTriangles(t, 0);
        hill.RecalculateNormals();
        hill.RecalculateBounds();
        if (hill.normals[nx * 20].y < 0f)
        {
            t.Reverse();
            hill.SetTriangles(t, 0);
            hill.RecalculateNormals();
        }
        Keep(hill);
        Material earth = Mat(
                "Hill",
                "Meadow",
                m =>
                {
                    m.SetFloat("_Kind", 0f);
                    m.SetFloat("_Cull", 2f);
                    m.renderQueue = 2476;
                }
            ),
            grass = Mat("Grass", "Meadow", m => m.SetFloat("_Kind", 1f)),
            petals = Mat(
                "Flowers",
                "Meadow",
                m =>
                {
                    m.SetFloat("_Kind", 2f);
                    m.SetFloat("_Cut", 1f);
                    m.renderQueue = 2477;
                }
            );
        Thing("Hill", parent, hill, earth).AddComponent<MeshCollider>().sharedMesh = hill;

        System.Random rnd = new System.Random(11);
        float R() => (float)rnd.NextDouble();
        float Clear(float x, float z) // where nothing may grow, and where it is trodden
        {
            if (Mathf.Abs(x - 13f) < 0.95f && z < 0.75f)
                return 0f;
            float worn =
                1f
                - 0.68f
                    * (
                        1f
                        - Smooth(
                            0.9f,
                            1.9f,
                            new Vector2(
                                (x - GirlAt.x + 0.45f) * 0.75f,
                                (z - GirlAt.y - 0.8f) * 0.5f
                            ).magnitude
                        )
                    );
            return worn
                * Mathf.Lerp(0.45f, 1f, Smooth(0.3f, 1.5f, new Vector2(x, z - 10f).magnitude));
        }
        const float step = 5f;
        const int each = 3300;
        int chunks = 0,
            blades = 0;
        for (float cx = -25f; cx < 25f; cx += step)
        for (float cz = -5f; cz < 24f; cz += step)
        {
            List<float[]> all = new List<float[]>();
            for (int i = 0; i < each; i++)
            {
                float x = cx + R() * step,
                    z = cz + R() * step,
                    y = Ground(x, z),
                    clear = Clear(x, z),
                    a = R(),
                    b = R(),
                    d = R(),
                    e = R();
                if (y < 0.1f || clear <= 0f)
                    continue;
                float tuft = 0.5f + 0.5f * Mathf.Sin(x * 2.3f + Mathf.Sin(z * 1.9f) * 2f);
                all.Add(
                    new[]
                    {
                        x,
                        y - 0.03f,
                        z,
                        clear
                            * (0.26f + 0.3f * a + 0.2f * tuft)
                            * (0.55f + 0.45f * Smooth(0.1f, 0.6f, y)),
                        b * 6.283f,
                        d,
                        e,
                    }
                );
            }
            if (all.Count < 30)
                continue;
            chunks++;
            blades += all.Count;
            Mesh Make(string name, Func<int, bool> take, int parts)
            {
                List<Vector3> p = new List<Vector3>(),
                    n = new List<Vector3>();
                List<Vector2> u = new List<Vector2>(),
                    k = new List<Vector2>();
                List<int> q = new List<int>();
                Vector3 mid = U(cx + step / 2f, 0f, cz + step / 2f);
                Bounds box = new Bounds(U(all[0][0], all[0][1], all[0][2]), Vector3.zero);
                for (int i = 0; i < all.Count; i++)
                {
                    if (!take(i))
                        continue;
                    float[] f = all[i];
                    int at = p.Count;
                    Vector3 root = U(f[0], f[1], f[2]);
                    box.Encapsulate(root);
                    for (int j = 0; j <= parts; j++)
                        foreach (int s in j == parts ? new[] { 0 } : new[] { -1, 1 })
                        {
                            p.Add(root);
                            n.Add(new Vector3(f[3], f[4], f[5]));
                            u.Add(new Vector2(j / (float)parts, s));
                            k.Add(new Vector2(f[6], i % 3 == 0 ? 0f : 1f));
                        }
                    for (int j = 0; j < parts; j++)
                    {
                        int o = at + j * 2;
                        if (j == parts - 1)
                            q.AddRange(new[] { o, o + 1, o + 2 });
                        else
                            q.AddRange(new[] { o, o + 1, o + 2, o + 1, o + 3, o + 2 });
                    }
                }
                Mesh m = new Mesh { name = name };
                m.SetVertices(p);
                m.SetNormals(n);
                m.SetUVs(0, u);
                m.SetUVs(1, k);
                m.SetTriangles(q, 0);
                box.Expand(2f);
                m.bounds = box;
                return Keep(m);
            }
            string id = "Grass " + cx + " " + cz;
            GameObject g = Node(id, parent);
            GameObject near = Thing("Near", g.transform, Make(id + " near", i => true, 4), grass),
                far = Thing("Far", g.transform, Make(id + " far", i => i % 3 == 0, 2), grass);
            LODGroup lod = g.AddComponent<LODGroup>();
            lod.SetLODs(
                new[]
                {
                    new LOD(0.19f, new Renderer[] { near.GetComponent<MeshRenderer>() }),
                    new LOD(0f, new Renderer[] { far.GetComponent<MeshRenderer>() }),
                }
            );
            lod.RecalculateBounds();
        }

        List<Vector3> fp = new List<Vector3>(),
            fn = new List<Vector3>();
        List<Color> fc = new List<Color>();
        List<Vector2> fu = new List<Vector2>(),
            fk = new List<Vector2>();
        List<int> ft = new List<int>();
        int flowers = 0;
        var leafy = new System.Random(7); // its own dice, so the meadow stays where it was
        for (int i = 0; i < 9000 && flowers < 1500; i++)
        {
            float x = R() * 48f - 24f,
                z = R() * 27f - 4f,
                y = Ground(x, z),
                lucky = R();
            bool view = Mathf.Abs(x) < 14f && z < 6f;
            if (
                y < 0.25f
                || Clear(x, z) <= 0f
                || Mathf.Abs(x - GirlAt.x + 0.45f) < 1.35f && z > GirlAt.y - 0.3f && z < 9f
                || new Vector2(x, z - 10f).magnitude < 1.4f
                || Mathf.Sin(x * 1.1f + z * 0.8f) + lucky < (view ? 0.5f : 0.85f)
            )
                continue;
            float h = 0.5f + 0.32f * R(),
                lean = R(),
                rn = R(),
                kind = R(),
                tone = kind < 0.4f ? 1f
                : kind < 0.75f ? 0.72f
                : 0.45f,
                radius = 0.06f + 0.11f * rn * rn;
            Vector3 root = U(x, y, z),
                face = new Vector3((R() - 0.5f) * 0.6f, 0.3f + 0.35f * R(), -0.9f).normalized;
            Color c = new Color(tone, rn, lean, 0f);
            int at = fp.Count;
            flowers++;
            void V(Vector2 u, Vector2 k)
            {
                fp.Add(root);
                fn.Add(face);
                fc.Add(c);
                fu.Add(u);
                fk.Add(k);
            }
            for (int j = 0; j < 4; j++)
                foreach (int s in new[] { -1, 1 })
                    V(new Vector2(9f, j / 3f), new Vector2(h, s));
            for (int j = 0; j < 3; j++)
            {
                int o = at + j * 2;
                ft.AddRange(new[] { o, o + 1, o + 2, o + 1, o + 3, o + 2 });
            }
            // Three thread leaves up the stem, as a cosmos has.
            for (int j = 0; j < 3; j++)
            {
                float up = 0.26f + 0.17f * j + 0.06f * (float)leafy.NextDouble(),
                    turn = (float)leafy.NextDouble() * 6.283f,
                    reach = 0.6f + 0.5f * (float)leafy.NextDouble();
                Vector3 tip = new Vector3(Mathf.Cos(turn) * 0.2f, 0.1f + 0.1f * (float)leafy.NextDouble(), Mathf.Sin(turn) * 0.2f) * reach;
                int o = fp.Count;
                foreach (int s in new[] { -1, 1, 0 })
                {
                    fp.Add(root);
                    fn.Add(s == 0 ? tip : Vector3.zero);
                    fc.Add(c);
                    fu.Add(new Vector2(7f, up));
                    fk.Add(new Vector2(h, s));
                }
                ft.AddRange(new[] { o, o + 1, o + 2 });
            }
            int mid = fp.Count;
            V(Vector2.zero, new Vector2(h, radius));
            for (int j = 0; j < 8; j++)
            {
                float q = j * Mathf.PI / 4f;
                V(new Vector2(Mathf.Cos(q), Mathf.Sin(q)) * 1.16f, new Vector2(h, radius));
            }
            for (int j = 0; j < 8; j++)
                ft.AddRange(new[] { mid, mid + 1 + j, mid + 1 + (j + 1) % 8 });
        }
        Mesh fm = new Mesh { name = "Flowers" };
        fm.SetVertices(fp);
        fm.SetNormals(fn);
        fm.SetColors(fc);
        fm.SetUVs(0, fu);
        fm.SetUVs(1, fk);
        fm.SetTriangles(ft, 0);
        fm.bounds = new Bounds(U(0f, 1f, 9f), new Vector3(52f, 4f, 32f));
        Thing("Flowers", parent, Keep(fm), petals);

        // seeds by day, fireflies by night
        List<Vector3> sp = new List<Vector3>();
        List<Vector2> su = new List<Vector2>(),
            sk = new List<Vector2>();
        List<int> st = new List<int>();
        for (int i = 0; i < 420; i++)
        {
            Vector3 p = new Vector3(R(), R(), R());
            float k = R();
            int at = sp.Count;
            foreach (
                Vector2 q in new[]
                {
                    new Vector2(-1, -1),
                    new Vector2(-1, 1),
                    new Vector2(1, 1),
                    new Vector2(1, -1),
                }
            )
            {
                sp.Add(p);
                su.Add(q);
                sk.Add(new Vector2(k, 0f));
            }
            st.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
        }
        Mesh sm = new Mesh { name = "Seeds" };
        sm.SetVertices(sp);
        sm.SetUVs(0, su);
        sm.SetUVs(1, sk);
        sm.SetTriangles(st, 0);
        sm.bounds = new Bounds(new Vector3(0f, 3f, -5f), new Vector3(48f, 8f, 34f));
        Thing("Seeds and fireflies", parent, Keep(sm), Mat("Seeds", "Seeds"));
        Debug.Log(
            "[manga-world] meadow: "
                + blades
                + " blades in "
                + chunks
                + " pieces, "
                + flowers
                + " flowers"
        );
    }

    // ---- fireworks: directions for each kind
    static Mesh[] Shells()
    {
        const int N = 620;
        System.Random rnd = new System.Random(9);
        float R() => (float)rnd.NextDouble();
        Vector3 Ball(int i, int n)
        {
            float y = 1f - 2f * (i + 0.5f) / n,
                a = i * 2.399963f,
                q = Mathf.Sqrt(1f - y * y);
            return new Vector3(Mathf.Cos(a) * q, y, Mathf.Sin(a) * q);
        }
        float[][] seg =
        {
            new[] { -0.8f, 0f, -0.8f, 1f },
            new[] { -0.8f, 1f, -0.38f, 0.58f },
            new[] { -0.38f, 0.58f, 0.38f, 0.58f },
            new[] { 0.38f, 0.58f, 0.8f, 1f },
            new[] { 0.8f, 1f, 0.8f, 0f },
        };
        Vector3 Cat(int i)
        {
            float u = i / (float)N,
                pi = Mathf.PI;
            if (u < 0.5f)
            {
                float k = u / 0.5f * 5f;
                float[] s = seg[(int)k];
                k %= 1f;
                return new Vector3(
                    Mathf.Lerp(s[0], s[2], k) + R() * 0.02f,
                    Mathf.Lerp(s[1], s[3], k) + R() * 0.02f - 0.2f,
                    0f
                );
            }
            if (u < 0.7f)
            {
                float a = pi + (u - 0.5f) / 0.2f * pi;
                return new Vector3(Mathf.Cos(a) * 0.8f, Mathf.Sin(a) * 0.62f - 0.2f, 0f);
            }
            if (u < 0.82f)
            {
                float a = R() * 6.2832f,
                    s = i % 2 == 0 ? -1f : 1f;
                return new Vector3(
                    s * 0.34f + Mathf.Cos(a) * 0.08f,
                    0.08f + Mathf.Sin(a) * 0.12f,
                    0f
                );
            }
            if (u < 0.9f)
            {
                float a = pi + (u - 0.82f) / 0.08f * pi * 2f;
                return new Vector3(
                    (a > pi * 2f ? 0.11f : -0.11f) + Mathf.Cos(a) * 0.11f,
                    Mathf.Sin(a % pi + pi) * 0.1f - 0.26f,
                    0f
                );
            }
            int w = (int)((u - 0.9f) * 40f);
            float t = R();
            return new Vector3(
                (w % 2 == 0 ? -1f : 1f) * (0.5f + t * 0.6f),
                -0.2f + (w > 1 ? -0.14f * t : 0.1f * t),
                0f
            );
        }
        Func<int, Vector3>[] kinds =
        {
            i => Ball(i, N),
            i =>
            {
                float s = 0.55f + 0.5f * R();
                return Ball(i % 90, 90) * s + Vector3.up * 0.15f;
            },
            i =>
            {
                float a = i / (float)N * 6.2832f;
                return new Vector3(
                    Mathf.Pow(Mathf.Sin(a), 3f) * 0.95f,
                    (
                        13f * Mathf.Cos(a)
                        - 5f * Mathf.Cos(2f * a)
                        - 2f * Mathf.Cos(3f * a)
                        - Mathf.Cos(4f * a)
                    ) / 17f,
                    (R() - 0.5f) * 0.05f
                );
            },
            Cat,
        };
        return kinds
            .Select(
                (f, k) =>
                {
                    List<Vector3> p = new List<Vector3>();
                    List<Vector2> u = new List<Vector2>(),
                        n = new List<Vector2>();
                    List<int> t = new List<int>();
                    for (int i = 0; i < N; i++)
                    {
                        Vector3 d = f(i);
                        int at = p.Count;
                        foreach (
                            Vector2 q in new[]
                            {
                                new Vector2(-1, 0),
                                new Vector2(-1, 1),
                                new Vector2(1, 1),
                                new Vector2(1, 0),
                            }
                        )
                        {
                            p.Add(d);
                            u.Add(q);
                            n.Add(new Vector2(i, 0f));
                        }
                        t.AddRange(new[] { at, at + 1, at + 2, at, at + 2, at + 3 });
                    }
                    Mesh m = new Mesh { name = "Shell " + k };
                    m.SetVertices(p);
                    m.SetUVs(0, u);
                    m.SetUVs(1, n);
                    m.SetTriangles(t, 0);
                    m.bounds = new Bounds(Vector3.zero, Vector3.one * 110f);
                    return Keep(m);
                }
            )
            .ToArray();
    }

    /// Traces the clouds twice around the horizon. Slow, so it is only done when the pictures are missing.
    public static void Clouds()
    {
        Directory.CreateDirectory(Gen);
        Directory.CreateDirectory("Logs/shots");
        AssetDatabase.Refresh();
        System.Random rnd = new System.Random(77);
        float R() => (float)rnd.NextDouble();
        List<Vector4> s = new List<Vector4>();
        void Tower(float x, float w, float h, int n, float z, float turn = 0f)
        {
            for (int i = 0; i < n; i++)
            {
                float f = i / (n - 1f),
                    half = w * (0.95f - 0.62f * f + 0.34f * Mathf.Sin(f * 5.2f) * f);
                Vector3 p =
                    Quaternion.Euler(0f, turn, 0f)
                    * new Vector3(
                        x + (R() * 2f - 1f) * half + f * f * 0.9f,
                        0.2f + f * h,
                        z + (R() - 0.5f) * 1.6f
                    );
                s.Add(new Vector4(p.x, p.y, p.z, 0.52f + R() * 0.42f + (1f - f) * 0.25f));
            }
        }
        Tower(5.3f, 2.7f, 4.7f, 26, -10.2f);
        Tower(-8.6f, 2.3f, 2.5f, 13, -10.5f);
        Tower(-2.3f, 1.5f, 0.75f, 6, -11.4f);
        Tower(0f, 2.4f, 3.4f, 18, -10.6f, 105f);
        Tower(0f, 1.9f, 1.6f, 9, -10.8f, -100f);
        Tower(0f, 2.8f, 5.2f, 28, -10.4f, 172f);
        Tower(0f, 1.8f, 2.2f, 10, -10.9f, 215f);
        for (float a = 0f; a < 360f; a += 5f)
        {
            float r = 11.2f + R(),
                q = (a + R() * 3f) * Mathf.Deg2Rad;
            s.Add(
                new Vector4(
                    Mathf.Sin(q) * r,
                    -0.1f + R() * 0.35f,
                    -Mathf.Cos(q) * r,
                    0.42f + R() * 0.3f
                )
            );
        }
        const int W = 8192,
            H = 2048,
            nx = 32,
            ny = 8;
        int tw = W / nx,
            th = H / ny;
        Material mat = new Material(Shader.Find("Hidden/MangaWorld/CloudBake"));
        RenderTexture rt = new RenderTexture(
            tw,
            th,
            0,
            RenderTextureFormat.ARGB32,
            RenderTextureReadWrite.Linear
        );
        int most = 0;
        for (int e = 0; e < 2; e++)
        {
            Texture2D pic = new Texture2D(W, H, TextureFormat.RGBA32, true, true)
            {
                name = "Clouds " + e,
                wrapModeU = TextureWrapMode.Repeat,
                wrapModeV = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear,
                anisoLevel = 4,
            };
            mat.SetFloat("_Evo", e * 0.9f);
            for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                float az = ((i + 0.5f) / nx - 0.5f) * 360f,
                    half = 180f / nx;
                float y0 = j * 1.2f / ny,
                    y1 = (j + 1) * 1.2f / ny;
                Vector4[] near = s.Where(q =>
                    {
                        float r = new Vector2(q.x, q.z).magnitude,
                            m = q.w + 1.1f,
                            a = Mathf.Abs(
                                Mathf.DeltaAngle(az, Mathf.Atan2(q.x, -q.z) * Mathf.Rad2Deg)
                            );
                        return a < half + Mathf.Asin(Mathf.Min(m / r, 1f)) * Mathf.Rad2Deg
                            && q.y + m > y0 * (r - m)
                            && q.y - m < y1 * (r + m);
                    })
                    .ToArray();
                most = Mathf.Max(most, near.Length);
                near = near.Take(40).ToArray();
                Vector4[] send = new Vector4[40];
                near.CopyTo(send, 0);
                mat.SetVectorArray("_S", send);
                mat.SetInt("_N", near.Length);
                mat.SetVector("_Rect", new Vector4(i / (float)nx, j / (float)ny, 1f / nx, 1f / ny));
                Graphics.Blit(null, rt, mat);
                RenderTexture.active = rt;
                pic.ReadPixels(new Rect(0, 0, tw, th), i * tw, j * th, false);
            }
            pic.Apply(true);
            File.WriteAllBytes("Logs/shots/clouds" + e + ".png", ImageConversion.EncodeToPNG(pic));
            EditorUtility.CompressTexture(
                pic,
                TextureFormat.BC7,
                UnityEditor.TextureCompressionQuality.Normal
            );
            pic.Apply(false, true);
            Save(pic, Gen + "/Clouds " + e + ".asset");
        }
        AssetDatabase.SaveAssets();
        Debug.Log("[manga-world] clouds: " + s.Count + " puffs, at most " + most + " in one tile");
    }

    static void Imports()
    {
        foreach (string f in Directory.GetFiles(Root + "/Textures", "*.png"))
        {
            TextureImporter i = (TextureImporter)AssetImporter.GetAtPath(f.Replace('\\', '/'));
            if (!i.sRGBTexture)
                continue;
            i.sRGBTexture = false;
            i.mipmapEnabled = true;
            i.anisoLevel = 8;
            i.maxTextureSize = 2048;
            i.alphaIsTransparency = false;
            i.wrapMode = TextureWrapMode.Clamp;
            i.textureCompression = TextureImporterCompression.CompressedHQ;
            i.SaveAndReimport();
        }
        foreach (string f in Directory.GetFiles(Root + "/Sounds", "*.wav"))
        {
            AudioImporter i = (AudioImporter)AssetImporter.GetAtPath(f.Replace('\\', '/'));
            if (
                i.defaultSampleSettings.compressionFormat == AudioCompressionFormat.Vorbis
                && i.defaultSampleSettings.quality < 0.75f
            )
                continue;
            AudioImporterSampleSettings s = i.defaultSampleSettings;
            s.compressionFormat = AudioCompressionFormat.Vorbis;
            s.quality = 0.7f;
            s.loadType = AudioClipLoadType.CompressedInMemory;
            i.defaultSampleSettings = s;
            i.SaveAndReimport();
        }
    }

    [MenuItem("Manga World/Build scene")]
    public static void Scene()
    {
        Directory.CreateDirectory(Gen);
        AssetDatabase.Refresh();
        if (!File.Exists(Gen + "/Clouds 1.asset"))
            Clouds();
        Programs();
        Imports();
        UnityEngine.SceneManagement.Scene scene = EditorSceneManager.NewScene(
            NewSceneSetup.EmptyScene,
            NewSceneMode.Single
        );
        Texture2D noise = new Texture2D(256, 256, TextureFormat.RHalf, false, true)
        {
            name = "Noise",
            wrapMode = TextureWrapMode.Repeat,
            filterMode = FilterMode.Bilinear,
        };
        System.Random rnd = new System.Random(1);
        ushort[] raw = new ushort[65536];
        for (int i = 0; i < raw.Length; i++)
            raw[i] = Mathf.FloatToHalf((float)rnd.NextDouble());
        noise.SetPixelData(raw, 0);
        noise.Apply(false, false);
        Save(noise, Gen + "/Noise.asset");
        CustomRenderTexture air = new CustomRenderTexture(
            128,
            128,
            RenderTextureFormat.RGHalf,
            RenderTextureReadWrite.Linear
        )
        {
            name = "Air",
            material = Mat("Air", "Air"),
            updateMode = CustomRenderTextureUpdateMode.Realtime,
            initializationMode = CustomRenderTextureUpdateMode.OnLoad,
            initializationColor = Color.black,
            doubleBuffered = true,
            wrapMode = TextureWrapMode.Clamp,
            filterMode = FilterMode.Bilinear,
        };
        Save(air, Gen + "/Air.asset");

        GameObject brain = Node("Line", null);
        Line line = brain.AddUdonSharpComponent<Line>();
        line.noise = noise;
        line.air = air;
        Texture2D c0 = Load<Texture2D>("Gen/Clouds 0.asset"),
            c1 = Load<Texture2D>("Gen/Clouds 1.asset");
        void Sky(Material m)
        {
            m.SetTexture("_CloudA", c0);
            m.SetTexture("_CloudB", c1);
        }
        RenderSettings.skybox = Mat("Sky", "Sky", Sky);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = Color.white * 0.62f;
        RenderSettings.fog = false;
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
        Light sun = Node("Light for people", null).AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.shadows = LightShadows.None;
        sun.color = Color.white;
        sun.intensity = 1f;
        sun.transform.rotation = Quaternion.Euler(48f, 215f, 0f);
        line.sun = sun;
        RenderSettings.sun = sun;

        // ---- water, twice: under and over the reflections
        Transform sea = Node("Sea", null).transform;
        List<Vector3> sv = new List<Vector3> { Vector3.zero };
        List<int> st = new List<int>();
        float[] radii = { 6f, 16f, 40f, 110f, 300f, 900f };
        const int around = 64;
        foreach (float r in radii)
            for (int i = 0; i < around; i++)
            {
                float a = i * Mathf.PI * 2f / around;
                sv.Add(new Vector3(Mathf.Sin(a) * r, 0f, Mathf.Cos(a) * r));
            }
        for (int i = 0; i < around; i++)
        {
            int n = (i + 1) % around;
            st.AddRange(new[] { 0, 1 + i, 1 + n });
            for (int j = 0; j + 1 < radii.Length; j++)
            {
                int a = 1 + j * around,
                    b = a + around;
                st.AddRange(new[] { a + i, b + i, b + n, a + i, b + n, a + n });
            }
        }
        Mesh water = new Mesh { name = "Water" };
        water.SetVertices(sv);
        water.SetTriangles(st, 0);
        water.RecalculateNormals();
        water.RecalculateBounds();
        Keep(water);
        Thing("Water", sea, water, Mat("Water", "Sea", Sky));
        Thing(
            "Crests",
            sea,
            water,
            Mat(
                "Crests",
                "Sea",
                m =>
                {
                    Sky(m);
                    m.SetFloat("_Top", 1f);
                    m.renderQueue = 2463;
                }
            )
        );
        // the surface itself, for things that are drawn later and must not show through it
        Thing(
            "Surface",
            sea,
            water,
            Mat(
                "Surface",
                "Sea",
                m =>
                {
                    Sky(m);
                    m.SetFloat("_Top", 2f);
                    m.SetFloat("_Write", 1f);
                    m.SetFloat("_Src", 0f);
                    m.SetFloat("_Dst", 1f);
                    m.renderQueue = 2464;
                }
            )
        );
        Transform walls = Node("Walls", null).transform;
        Wall(walls, -700f, -1.12f, -700f, 1400f, 1f, 1400f);
        foreach (
            float[] w in new[]
            {
                new[] { -160f, -160f, 1f, 320f },
                new[] { 159f, -160f, 1f, 320f },
                new[] { -160f, -161f, 320f, 1f },
                new[] { -160f, 160f, 320f, 1f },
            }
        )
            Wall(walls, w[0], -1f, w[1], w[2], 40f, w[3]);

        Material solid = Mat("Solid", "Solid"),
            mirror = Mat(
                "Mirrored",
                "Solid",
                m =>
                {
                    m.SetFloat("_Flip", -1f);
                    m.SetFloat("_Cull", 1f);
                    m.SetFloat("_Ref", 2f);
                    m.SetFloat("_Comp", 3f);
                    m.renderQueue = 2461;
                }
            ),
            body = Mat("Body", "Body");
        GameObject Twice(string name, Transform parent, Mesh m)
        {
            GameObject g = Thing(name, parent, m, solid);
            GameObject e = Thing("Reflection", g.transform, m, mirror);
            return g;
        }
        Transform world = Node("World", null).transform;
        Twice("Railway", world, Railway());
        Twice("Station", world, Station(walls));
        Wall(walls, -165f, -0.2f, TrackZ - 1.3f, 330f, 0.45f, 2.6f);
        Meadow(Node("Meadow", null).transform, line);

        // ---- the train
        Mesh train = Train(out Mesh da, out Mesh db);
        GameObject t = Twice("Train", null, train);
        line.train = t.transform;
        line.leavesA = Twice("Doors left", t.transform, da).transform;
        line.leavesB = Twice("Doors right", t.transform, db).transform;
        Transform cabin = Node("Cabin", t.transform).transform;
        line.cabin = cabin.gameObject;
        float tz = TrackZ - 1.3f,
            tw = Wide,
            len = Car * 3f + 1f;
        Wall(cabin, 0f, 1.0f, tz, len, 0.23f, tw);
        Wall(cabin, 0f, 1.23f, tz, len, 2.2f, 0.1f);
        Wall(cabin, -0.1f, 1.23f, tz, 0.16f, 2.2f, tw);
        Wall(cabin, len - 0.06f, 1.23f, tz, 0.16f, 2.2f, tw);
        List<VRCStation> seats = new List<VRCStation>();
        for (int c = 0; c < 3; c++)
        {
            float x = c * (Car + 0.5f),
                d1 = 0.55f + 1.53f,
                d2 = 0.55f + 1.53f * 5f;
            foreach (
                float[] q in new[]
                {
                    new[] { 0f, d1 },
                    new[] { d1 + 1.12f, d2 },
                    new[] { d2 + 1.12f, Car },
                }
            )
                Wall(cabin, x + q[0], 1.23f, tz + tw - 0.1f, q[1] - q[0], 2.2f, 0.1f);
            if (c < 2)
                foreach (
                    float[] q in new[]
                    {
                        new[] { 0f, tw / 2f - 0.5f },
                        new[] { tw / 2f + 0.5f, tw / 2f - 0.5f },
                    }
                )
                    Wall(cabin, x + Car - 0.06f, 1.23f, tz + q[0], 0.62f, 2.2f, q[1]);
            for (int s = 0; s < 2; s++)
            {
                Wall(
                    cabin,
                    x + 3.4f,
                    1.23f,
                    s == 0 ? tz + tw - 0.58f : tz + 0.08f,
                    4.6f,
                    0.44f,
                    0.5f
                );
                for (int k = 0; k < 4; k++)
                {
                    float sx = x + 3.4f + 0.575f + 1.15f * k,
                        sz = s == 0 ? tz + tw - 0.4f : tz + 0.4f;
                    GameObject g = Node("Seat", t.transform, U(sx, 1.68f, sz), s == 0 ? 0f : 180f);
                    BoxCollider hit = g.AddComponent<BoxCollider>();
                    hit.isTrigger = true;
                    hit.center = new Vector3(0f, 0.25f, 0f);
                    hit.size = new Vector3(1.05f, 0.7f, 0.6f);
                    VRCStation v = g.AddComponent<VRCStation>();
                    v.PlayerMobility = VRC.SDKBase.VRCStation.Mobility.ImmobilizeForVehicle;
                    v.canUseStationFromStation = true;
                    v.seated = true;
                    v.stationEnterPlayerLocation = g.transform;
                    v.stationExitPlayerLocation = Node(
                        "Exit",
                        g.transform,
                        new Vector3(0f, -0.42f, 0.62f)
                    ).transform;
                    seats.Add(v);
                    Seat p = g.AddUdonSharpComponent<Seat>();
                    VRC.Udon.UdonBehaviour u = UdonSharpEditorUtility.GetBackingUdonBehaviour(p);
                    u.interactText = "Sit";
                    u.proximity = 2.5f;
                    UdonSharpEditorUtility.CopyProxyToUdon(p);
                }
            }
        }
        line.seats = seats.ToArray();
        line.trainSound = Sound(
            Node("Wheels", t.transform, U(Car * 1.5f, 1.4f, TrackZ)),
            "train",
            true,
            0f,
            6f,
            90f
        );
        line.bell = Load<AudioClip>("Sounds/bell.wav");
        line.bellSound = Sound(
            Node("Bell", null, U(StationX + 5f, 3.3f, TrackZ + 3f)),
            null,
            false,
            1f,
            5f,
            60f
        );

        // ---- the girl, her cat and what stands on the hill
        Transform hill = Node("On the hill", null).transform;
        float gy = Ground(GirlAt.x, GirlAt.y) - 0.01f;
        GameObject girl = Thing("Girl", hill, Girl(), body, U(GirlAt.x, gy, GirlAt.y));
        CapsuleCollider cap = girl.AddComponent<CapsuleCollider>();
        cap.center = new Vector3(0f, 0.8f, 0f);
        cap.height = 1.6f;
        cap.radius = 0.2f;
        Cat(out Mesh cat, out Mesh head, out Mesh stone);
        Vector3 rock = U(GirlAt.x - 1.08f, gy, GirlAt.y);
        GameObject rg = Thing("Stone", hill, stone, body, rock);
        rg.AddComponent<MeshCollider>().sharedMesh = stone;
        GameObject cg = Thing("Cat", hill, cat, body, rock + Vector3.up * 0.455f);
        BoxCollider cb = cg.AddComponent<BoxCollider>();
        cb.isTrigger = true;
        cb.center = new Vector3(0f, 0.3f, 0f);
        cb.size = new Vector3(0.4f, 0.65f, 0.4f);
        Press(cg, line, 5, "Pet the cat");
        line.catHead = Thing(
            "Head",
            cg.transform,
            head,
            body,
            new Vector3(0f, 0.34f, 0.01f)
        ).transform;
        line.catSound = Sound(
            Node("Voice", cg.transform, new Vector3(0f, 0.45f, 0f)),
            null,
            false,
            1f,
            1.5f,
            18f
        );
        line.meow = Load<AudioClip>("Sounds/cat.wav");

        Material Print(string name, Action<Material> more = null) =>
            Mat(
                name,
                "Paper",
                m =>
                {
                    m.SetTexture("_MainTex", Load<Texture2D>("Textures/" + name + ".png"));
                    more?.Invoke(m);
                }
            );
        void Clear(Material m, int queue)
        {
            m.SetFloat("_Src", 5f);
            m.SetFloat("_Dst", 10f);
            m.SetFloat("_Write", 0f);
            m.renderQueue = queue;
        }
        // the sign, hung from a beam
        Vector3 sp = U(-7.7f, Ground(-7.7f, 4.6f), 4.6f);
        Transform sign = Node("Sign", hill, sp, -52f).transform;
        Solid post = new Solid();
        foreach (float x in new[] { -1.85f, 1.75f })
            post.Box(x, -0.3f, -0.05f, 0.1f, 3.5f, 0.1f, 0.33f);
        post.Box(-2.05f, 3.2f, -0.06f, 4.1f, 0.12f, 0.12f, 0.33f);
        Thing("Beam", sign, Keep(post.Build("Beam")), solid);
        Wall(sign, -1.85f, -0.3f, -0.05f, 0.1f, 3.5f, 0.1f);
        Wall(sign, 1.75f, -0.3f, -0.05f, 0.1f, 3.5f, 0.1f);
        Transform plate = Node("Plate", sign, new Vector3(0f, 3.2f, 0f)).transform;
        line.plate = plate;
        Solid rods = new Solid();
        foreach (float x in new[] { -1.05f, 1.02f })
            rods.Box(x, -0.75f, -0.015f, 0.03f, 0.75f, 0.03f, 0.95f);
        rods.Box(-1.45f, -1.95f, -0.02f, 2.9f, 1.218f, 0.04f, 0.99f, 0f);
        Thing("Rods", plate, Keep(rods.Build("Rods")), solid);
        Mesh page = Keep(Plane("Plate", 2.9f, 1.218f));
        Material pm = Print("sign");
        Thing("Print", plate, page, pm, new Vector3(0f, -1.341f, -0.024f));
        Thing("Print behind", plate, page, pm, new Vector3(0f, -1.341f, 0.024f), 180f);
        // the timetable
        Vector3 tp = U(3.6f, Ground(3.6f, 8.2f), 8.2f);
        Transform table = Node("Timetable", hill, tp, 52f).transform;
        Solid legs = new Solid();
        foreach (float x in new[] { -0.6f, 0.54f })
            legs.Box(x, -0.3f, -0.03f, 0.06f, 1.95f, 0.06f, 0.33f);
        legs.Box(-0.7f, 0.9f, 0.03f, 1.4f, 0.7f, 0.03f, 0.99f);
        Thing("Legs", table, Keep(legs.Build("Legs")), solid);
        Wall(table, -0.7f, -0.3f, -0.03f, 1.4f, 1.95f, 0.09f);
        Transform board = Node("Board", table, new Vector3(0f, 1.25f, -0.064f)).transform;
        Thing("Print", board, Keep(Plane("Table", 1.4f, 0.7f)), Print("timetable"));
        Solid dot = new Solid();
        dot.Box(-0.028f, -0.028f, 0f, 0.056f, 0.056f, 0.012f, 0.05f);
        dot.Box(-0.014f, -0.014f, 0.012f, 0.028f, 0.028f, 0.004f, 1f, 1f);
        line.marker = Thing(
            "Marker",
            board,
            Keep(dot.Build("Marker")),
            solid,
            new Vector3(-0.49f, 0.0766f, -0.002f)
        ).transform;
        void Button(string name, float x, float y, float w, float h, int key)
        {
            GameObject g = Node(name, board, new Vector3(x, y, -0.01f));
            BoxCollider b = g.AddComponent<BoxCollider>();
            b.isTrigger = true;
            b.size = new Vector3(w, h, 0.04f);
            Press(g, line, key, name);
        }
        Button("Noon", -0.495f, 0.02f, 0.4f, 0.32f, 0);
        Button("Sunset", 0f, 0.02f, 0.4f, 0.32f, 1);
        Button("Midnight", 0.495f, 0.02f, 0.4f, 0.32f, 2);
        Button("Every train brings the next hour", -0.32f, -0.231f, 0.6f, 0.13f, 3);
        Button("Stop or start the wind", 0.32f, -0.231f, 0.6f, 0.13f, 4);
        // ---- fireworks, drawn sounds, sound
        line.kinds = Shells();
        Transform show = Node("Fireworks", null).transform;
        Material shell = Mat("Shell", "Shell"),
            echo = Mat(
                "Shell mirrored",
                "Shell",
                m =>
                {
                    m.SetFloat("_Flip", -1f);
                    m.SetFloat("_Ref", 2f);
                    m.SetFloat("_Comp", 3f);
                    m.SetFloat("_Z", 8f);
                }
            );
        line.shells = new MeshRenderer[8];
        line.echoes = new MeshRenderer[8];
        line.shellShapes = new MeshFilter[8];
        line.echoShapes = new MeshFilter[8];
        line.booms = new AudioSource[8];
        line.words = new MeshRenderer[6];
        for (int i = 0; i < 8; i++)
        {
            GameObject a = Thing("Shell " + i, show, line.kinds[0], shell),
                b = Thing("Mirrored " + i, show, line.kinds[0], echo);
            line.shells[i] = a.GetComponent<MeshRenderer>();
            line.echoes[i] = b.GetComponent<MeshRenderer>();
            line.shellShapes[i] = a.GetComponent<MeshFilter>();
            line.echoShapes[i] = b.GetComponent<MeshFilter>();
            line.booms[i] = Sound(Node("Boom " + i, show), null, false, 1f, 30f, 260f);
        }
        Material words = Print(
            "sounds",
            m =>
            {
                m.SetFloat("_Kind", 2f);
                m.SetFloat("_Cull", 0f);
                Clear(m, 3015);
            }
        );
        Mesh word = Keep(Plane("Word", 2f, 0.5f));
        for (int i = 0; i < 6; i++)
            line.words[i] = Thing("Drawn sound " + i, show, word, words)
                .GetComponent<MeshRenderer>();
        line.boom = Load<AudioClip>("Sounds/boom.wav");
        line.crackle = Load<AudioClip>("Sounds/crackle.wav");
        line.whistle = Load<AudioClip>("Sounds/whistle.wav");
        line.puff = Load<AudioClip>("Sounds/puff.wav");
        line.puffSound = Sound(Node("Puff", null), null, false, 1f, 2f, 20f);
        line.windSound = Sound(Node("Wind", null), "wind", true, 0f, 0f, 0f);
        line.cricketSound = Sound(Node("Crickets", null), "crickets", true, 0f, 0f, 0f);
        line.seaSound = Sound(Node("Waves", null, U(0f, 0.5f, -9f)), "sea", true, 0.55f, 9f, 70f);

        Mesh full = Plane("Page", 2f, 2f);
        full.bounds = new Bounds(Vector3.zero, Vector3.one * 3000f);
        Thing("Page", null, Keep(full), Mat("Page", "Page"));

        // ---- where people come in, and the camera they get
        Transform spawn = Node("Start", null, U(0f, Ground(0f, 10f) + 0.02f, 10f)).transform;
        Camera cam = Node("Reference camera", null, spawn.position + Vector3.up * 1.6f)
            .AddComponent<Camera>();
        cam.nearClipPlane = 0.05f;
        cam.farClipPlane = 1200f;
        cam.gameObject.tag = "MainCamera";
        cam.gameObject.SetActive(true);
        cam.allowHDR = false;
        GameObject root = new GameObject("VRCWorld");
        VRCSceneDescriptor d = root.AddComponent<VRCSceneDescriptor>();
        d.spawns = new[] { spawn };
        d.ReferenceCamera = cam.gameObject;
        d.RespawnHeightY = -20f;
        root.AddComponent<PipelineManager>();
        foreach (Transform g in new[] { sea, world })
        foreach (Renderer r in g.GetComponentsInChildren<Renderer>())
            GameObjectUtility.SetStaticEditorFlags(r.gameObject, 0);
        UdonSharpEditorUtility.CopyProxyToUdon(line);
        EditorSceneManager.SaveScene(scene, ScenePath);
        AssetDatabase.SaveAssets();
        Debug.Log("[manga-world] scene saved");
    }

    [MenuItem("Manga World/Build world file")]
    public static void Bundle()
    {
        NamedBuildTarget target = NamedBuildTarget.Standalone;
        string before = PlayerSettings.GetScriptingDefineSymbols(target);
        if (!UpdateLayers.AreLayersSetup())
            UpdateLayers.SetupEditorLayers();
        if (!UpdateLayers.IsCollisionLayerMatrixSetup())
            UpdateLayers.SetupCollisionLayerMatrix();
        EnvConfig.ConfigurePlayerSettings();
        AssetDatabase.SaveAssets();
        if (PlayerSettings.GetScriptingDefineSymbols(target) != before)
            throw new InvalidOperationException("Project was set up. Run again.");
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        if (!VRCBuildPipelineCallbacks.OnVRCSDKBuildRequested(VRCSDKRequestedBuildType.Scene))
            throw new InvalidOperationException("A check stopped the build.");
        VRC_SdkBuilder.shouldBuildUnityPackage = false;
        VRC_SdkBuilder.PreBuildBehaviourPackaging();
        if (!VRC_SdkBuilder.RunExportSceneResource())
            throw new InvalidOperationException("The SDK did not build the world.");
        string made = UnityWebRequest.UnEscapeURL(EditorPrefs.GetString("lastVRCPath")),
            copy =
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                + "/AppData/LocalLow/VRChat/VRChat/Worlds/manga-world.vrcw";
        File.Copy(made, copy, true);
        Debug.Log("[manga-world] world file " + new FileInfo(copy).Length + " bytes");
    }
}
