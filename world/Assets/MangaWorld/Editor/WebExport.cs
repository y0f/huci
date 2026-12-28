using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

/// Packs the meshes and walls of the built scene for the preview in docs/.
/// File: length of the list, the list as JSON, then vertices (36 bytes: place, normal, colour, uv, uv2) and indices.
public static class WebExport
{
    static string N(float f) => Math.Round(f, 5).ToString(CultureInfo.InvariantCulture);

    static string M(Matrix4x4 m) =>
        "[" + string.Join(",", Enumerable.Range(0, 16).Select(i => N(m[i]))) + "]";

    [MenuItem("Manga World/Export web preview")]
    public static void Web()
    {
        EditorSceneManager.OpenScene("Assets/MangaWorld/MangaWorld.unity", OpenSceneMode.Single);
        Line line = UnityEngine.Object.FindObjectOfType<Line>();
        UdonSharpEditor.UdonSharpEditorUtility.CopyUdonToProxy(line);
        MemoryStream data = new MemoryStream();
        BinaryWriter w = new BinaryWriter(data);
        Dictionary<Mesh, int> known = new Dictionary<Mesh, int>();
        List<string> meshes = new List<string>(),
            things = new List<string>(),
            walls = new List<string>(),
            seats = new List<string>();
        Dictionary<Transform, string> movers = new Dictionary<Transform, string>
        {
            { line.train, "train" },
            { line.leavesA, "leavesA" },
            { line.leavesB, "leavesB" },
            { line.plate, "plate" },
            { line.catHead, "head" },
            { line.marker, "marker" },
        };
        Transform Mover(Transform t)
        {
            while (t != null && !movers.ContainsKey(t))
                t = t.parent;
            return t;
        }
        string On(Transform t)
        {
            Transform m = Mover(t);
            return m == null ? "\"\"" : "\"" + movers[m] + "\"";
        }
        Matrix4x4 Local(Transform t)
        {
            Transform m = Mover(t);
            return m == null ? t.localToWorldMatrix : m.worldToLocalMatrix * t.localToWorldMatrix;
        }
        int Add(Mesh m)
        {
            if (known.TryGetValue(m, out int at))
                return at;
            Vector3[] v = m.vertices,
                n = m.normals;
            Color[] c = m.colors;
            Vector2[] u = m.uv,
                s = m.uv2;
            int[] t = m.triangles;
            while (data.Length % 4 != 0)
                w.Write((byte)0);
            long start = data.Length;
            for (int i = 0; i < v.Length; i++)
            {
                w.Write(v[i].x);
                w.Write(v[i].y);
                w.Write(v[i].z);
                Vector3 q = n.Length > 0 ? n[i] : Vector3.up;
                foreach (float f in new[] { q.x, q.y, q.z, 0f })
                    w.Write((sbyte)Mathf.RoundToInt(Mathf.Clamp(f, -1f, 1f) * 127f));
                Color k = c.Length > 0 ? c[i] : Color.white;
                foreach (float f in new[] { k.r, k.g, k.b, k.a })
                    w.Write((byte)Mathf.RoundToInt(Mathf.Clamp01(f) * 255f));
                Vector2 a = u.Length > 0 ? u[i] : Vector2.zero,
                    b = s.Length > 0 ? s[i] : Vector2.zero;
                w.Write(a.x);
                w.Write(a.y);
                w.Write(b.x);
                w.Write(b.y);
            }
            long index = data.Length;
            bool wide = v.Length > 65535;
            foreach (int i in t)
                if (wide)
                    w.Write(i);
                else
                    w.Write((ushort)i);
            meshes.Add(
                "["
                    + start
                    + ","
                    + v.Length
                    + ","
                    + index
                    + ","
                    + t.Length
                    + ","
                    + (wide ? 1 : 0)
                    + "]"
            );
            return known[m] = meshes.Count - 1;
        }
        foreach (
            MeshRenderer r in UnityEngine
                .Object.FindObjectsOfType<MeshRenderer>(true)
                .OrderBy(r => r.sharedMaterial.renderQueue)
        )
        {
            string mat = r.sharedMaterial.name;
            if (
                new[]
                {
                    "Grass",
                    "Mirrored",
                    "Crests",
                    "Surface",
                    "Page",
                    "Shell",
                    "Shell mirrored",
                }.Contains(mat)
                || mat == "sounds" && r.name != "Drawn sound 0"
            )
                continue;
            things.Add(
                "{\"name\":\""
                    + r.name
                    + "\",\"mat\":\""
                    + mat
                    + "\",\"mesh\":"
                    + Add(r.GetComponent<MeshFilter>().sharedMesh)
                    + ",\"on\":"
                    + On(r.transform)
                    + ",\"m\":"
                    + M(Local(r.transform))
                    + "}"
            );
        }
        string shells = string.Join(",", line.kinds.Select(Add));
        foreach (BoxCollider b in UnityEngine.Object.FindObjectsOfType<BoxCollider>(true))
        {
            string kind =
                b.GetComponent<Key>() ? "key" + b.GetComponent<Key>().key
                : b.GetComponent<Seat>() ? "seat"
                : "";
            if (kind == "" && b.size.x > 1000f)
                continue;
            Vector3 half = b.size / 2f;
            walls.Add(
                "{\"on\":"
                    + On(b.transform)
                    + ",\"kind\":\""
                    + kind
                    + "\",\"m\":"
                    + M(Local(b.transform) * Matrix4x4.Translate(b.center))
                    + ",\"half\":["
                    + N(half.x)
                    + ","
                    + N(half.y)
                    + ","
                    + N(half.z)
                    + "]}"
            );
        }
        string rest = string.Join(
            ",",
            movers.Select(p =>
            {
                Transform up = p.Key.parent;
                return "\""
                    + p.Value
                    + "\":{\"on\":"
                    + On(up)
                    + ",\"up\":"
                    + (up == null ? M(Matrix4x4.identity) : M(Local(up)))
                    + ",\"at\":["
                    + N(p.Key.localPosition.x)
                    + ","
                    + N(p.Key.localPosition.y)
                    + ","
                    + N(p.Key.localPosition.z)
                    + "]}";
            })
        );

        // one blade is seven numbers; the page makes the strip. Every third blade first: those stay in the distance.
        List<string> meadow = new List<string>();
        while (data.Length % 4 != 0)
            w.Write((byte)0);
        foreach (
            LODGroup g in UnityEngine.Object.FindObjectsOfType<LODGroup>().OrderBy(g => g.name)
        )
        {
            Mesh m = g.transform.Find("Near").GetComponent<MeshFilter>().sharedMesh;
            Vector3[] v = m.vertices,
                n = m.normals;
            Vector2[] k = m.uv2;
            List<int> few = new List<int>(),
                more = new List<int>();
            for (int i = 0; i < v.Length; i += 9)
                (k[i].y < 0.5f ? few : more).Add(i);
            Vector3 lo = v.Aggregate(Vector3.Min),
                hi = v.Aggregate(Vector3.Max);
            meadow.Add(
                "["
                    + data.Length
                    + ","
                    + few.Count
                    + ","
                    + (few.Count + more.Count)
                    + ","
                    + string.Join(",", new[] { lo.x, lo.y, lo.z, hi.x, hi.y, hi.z }.Select(N))
                    + "]"
            );
            foreach (int i in few.Concat(more))
            {
                foreach (
                    float f in new[]
                    {
                        v[i].x,
                        v[i].y,
                        v[i].z,
                        n[i].x,
                        n[i].y / 6.2832f,
                        n[i].z,
                        k[i].x,
                    }
                )
                    w.Write(Mathf.FloatToHalf(f));
                w.Write(Mathf.FloatToHalf(k[i].y));
            }
        }
        string json =
            "{\"meshes\":["
            + string.Join(",", meshes)
            + "],\"things\":["
            + string.Join(",", things)
            + "],\"shells\":["
            + shells
            + "],\"walls\":["
            + string.Join(",", walls)
            + "],\"movers\":{"
            + rest
            + "},\"meadow\":["
            + string.Join(",", meadow)
            + "]}";
        while (json.Length % 4 != 0)
            json += " ";
        using (FileStream f = File.Create("docs/world.gz"))
        using (GZipStream z = new GZipStream(f, System.IO.Compression.CompressionLevel.Optimal))
        {
            z.Write(BitConverter.GetBytes(json.Length), 0, 4);
            z.Write(System.Text.Encoding.ASCII.GetBytes(json), 0, json.Length);
            data.WriteTo(z);
        }
        Debug.Log(
            "[manga-world] web: "
                + meshes.Count
                + " meshes, "
                + things.Count
                + " things, "
                + walls.Count
                + " walls, "
                + data.Length
                + " bytes, packed "
                + new FileInfo("docs/world.gz").Length
        );
    }
}
