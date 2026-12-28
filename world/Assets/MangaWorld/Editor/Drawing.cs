using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

/// Geometry in the coordinates of the site: metres, y up, the page looks down -z. Everything turns to Unity's +z when a mesh is made.
public class Solid
{
    readonly List<Vector3> v = new List<Vector3>(),
        n = new List<Vector3>();
    readonly List<Color> c = new List<Color>();
    readonly List<Vector2> u = new List<Vector2>(),
        s = new List<Vector2>();
    readonly List<int> t = new List<int>();

    public static float Grey(string hex)
    {
        float P(int i) => int.Parse(hex.Substring(i, 2), NumberStyles.HexNumber) / 255f;
        return P(1) * 0.30f + P(3) * 0.55f + P(5) * 0.15f;
    }

    void Corner(Vector3 p, Vector3 normal, Color col, Vector2 uv, Vector2 size)
    {
        v.Add(new Vector3(p.x, p.y, -p.z));
        n.Add(new Vector3(normal.x, normal.y, -normal.z));
        c.Add(col);
        u.Add(uv);
        s.Add(size);
    }

    /// Counter-clockwise seen from outside. first and last: whether the pen draws the edges a-b and d-c. ink: the whole face is one line.
    public void Quad(
        Vector3 a,
        Vector3 b,
        Vector3 d,
        Vector3 e,
        Vector3 normal,
        float grey,
        float glow = 0f,
        bool first = true,
        bool last = true,
        bool ink = false
    )
    {
        int k = v.Count;
        float w = (b - a).magnitude,
            h = (e - a).magnitude;
        Vector2 size = ink ? new Vector2(-2f, 0f) : new Vector2(w, h);
        Color col = new Color(grey, glow, first ? 1f : 0f, last ? 1f : 0f);
        Corner(a, normal, col, Vector2.zero, size);
        Corner(b, normal, col, new Vector2(w, 0f), size);
        Corner(d, normal, col, new Vector2(w, h), size);
        Corner(e, normal, col, new Vector2(0f, h), size);
        t.AddRange(new[] { k, k + 2, k + 1, k, k + 3, k + 2 });
    }

    public void Box(float x, float y, float z, float w, float h, float l, float g, float e = 0f)
    {
        float X = x + w,
            Y = y + h,
            Z = z + l;
        Vector3 P(float a, float b, float d) => new Vector3(a, b, d);
        Quad(P(x, y, Z), P(X, y, Z), P(X, Y, Z), P(x, Y, Z), Vector3.forward, g, e);
        Quad(P(X, y, z), P(x, y, z), P(x, Y, z), P(X, Y, z), Vector3.back, g, e);
        Quad(P(x, Y, Z), P(X, Y, Z), P(X, Y, z), P(x, Y, z), Vector3.up, g, e);
        Quad(P(x, y, z), P(X, y, z), P(X, y, Z), P(x, y, Z), Vector3.down, g, e);
        Quad(P(X, y, Z), P(X, y, z), P(X, Y, z), P(X, Y, Z), Vector3.right, g, e);
        Quad(P(x, y, z), P(x, y, Z), P(x, Y, Z), P(x, Y, z), Vector3.left, g, e);
    }

    public void Box(
        float x,
        float y,
        float z,
        float w,
        float h,
        float l,
        string hex,
        float e = 0f
    ) => Box(x, y, z, w, h, l, Grey(hex), e);

    public void Beam(Vector3 a, Vector3 b, float w, float g, bool ink = false) // a thin square bar between two points
    {
        Vector3 d = (b - a).normalized,
            r = Vector3.Cross(d, Mathf.Abs(d.y) > 0.9f ? Vector3.right : Vector3.up).normalized * w,
            q = Vector3.Cross(r, d).normalized * w;
        void Side(Vector3 o, Vector3 k) =>
            Quad(
                a + o - k,
                a + o + k,
                b + o + k,
                b + o - k,
                o.normalized,
                g,
                0f,
                false,
                false,
                ink
            );
        if (Vector3.Dot(Vector3.Cross(q, d), r) < 0f)
            q = -q;
        Side(r, q);
        Side(-r, -q);
        Side(q, -r);
        Side(-q, r);
    }

    public Mesh Build(string name)
    {
        Mesh m = new Mesh
        {
            name = name,
            indexFormat =
                v.Count > 65000
                    ? UnityEngine.Rendering.IndexFormat.UInt32
                    : UnityEngine.Rendering.IndexFormat.UInt16,
        };
        m.SetVertices(v);
        m.SetNormals(n);
        m.SetColors(c);
        m.SetUVs(0, u);
        m.SetUVs(1, s);
        m.SetTriangles(t, 0);
        m.RecalculateBounds();
        return m;
    }
}

/// Soft things: lofts through the outlines of the drawing, and strands that swing.
public class Body
{
    readonly List<Vector3> v = new List<Vector3>();
    readonly List<Color> c = new List<Color>();
    readonly List<Vector2> u = new List<Vector2>();
    readonly List<int> t = new List<int>();
    int part;

    int Add(Vector3 p, Color col, Vector2 uv)
    {
        v.Add(new Vector3(p.x, p.y, -p.z));
        c.Add(col);
        u.Add(uv);
        return v.Count - 1;
    }

    void Begin()
    {
        part = t.Count;
    }

    void End() // turn the part so that it faces outwards
    {
        Vector3 mid = Vector3.zero;
        for (int i = part; i < t.Count; i++)
            mid += v[t[i]] / (t.Count - part);
        float sum = 0f;
        for (int i = part; i < t.Count; i += 3)
            sum += Vector3.Dot(v[t[i]] - mid, Vector3.Cross(v[t[i + 1]] - mid, v[t[i + 2]] - mid));
        if (sum < 0f)
            for (int i = part; i < t.Count; i += 3)
                (t[i + 1], t[i + 2]) = (t[i + 2], t[i + 1]);
    }

    void Ring(int a, int b, int n, bool closed = true)
    {
        for (int i = 0; i < (closed ? n : n - 1); i++)
        {
            int j = (i + 1) % n;
            t.AddRange(new[] { a + i, b + i, b + j, a + i, b + j, a + j });
        }
    }

    static Color Tone(float light, float shade, float s = 0f, float k = 0f) =>
        new Color(light, shade, s, k);

    /// Rings stacked between bottom and top: centre, half width and half depth as functions of 0..1.
    public void Stack(
        int rings,
        int sides,
        Func<float, Vector3> centre,
        Func<float, Vector2> half,
        float light,
        float shade
    )
    {
        Begin();
        int first = v.Count;
        for (int j = 0; j < rings; j++)
        {
            float w = j / (rings - 1f);
            Vector3 o = centre(w);
            Vector2 h = half(w);
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                Add(
                    o + new Vector3(Mathf.Cos(a) * h.x, 0f, Mathf.Sin(a) * h.y),
                    Tone(light, shade),
                    Vector2.zero
                );
            }
        }
        for (int j = 0; j + 1 < rings; j++)
            Ring(first + j * sides, first + (j + 1) * sides, sides);
        foreach (int j in new[] { 0, rings - 1 })
        {
            int m = Add(centre(j == 0 ? 0f : 1f), Tone(light, shade), Vector2.zero),
                r = first + j * sides;
            for (int i = 0; i < sides; i++)
            {
                int k = (i + 1) % sides;
                if (j == 0)
                    t.AddRange(new[] { m, r + i, r + k });
                else
                    t.AddRange(new[] { m, r + k, r + i });
            }
        }
        End();
    }

    /// A round body whose silhouette is an outline of the drawing.
    public void Loft(
        List<Vector2> path,
        Func<Vector2, Vector2> place,
        float ratio,
        float light,
        float shade,
        int rings = 18,
        float z = 0f,
        float top = 1f,
        int sides = 24
    )
    {
        float lo = path.Min(p => p.y),
            hi = Mathf.Lerp(lo, path.Max(p => p.y), top);
        Vector2 Span(float w)
        {
            float y = Mathf.Lerp(lo, hi, w),
                a = 9f,
                b = -9f;
            for (int i = 0; i < path.Count; i++)
            {
                Vector2 p = path[i],
                    q = path[(i + 1) % path.Count];
                if ((p.y <= y) == (q.y <= y))
                    continue;
                float x = Mathf.Lerp(p.x, q.x, (y - p.y) / (q.y - p.y));
                a = Mathf.Min(a, x);
                b = Mathf.Max(b, x);
            }
            return new Vector2(a, b);
        }
        float W(float w) => Mathf.Clamp(0.5f - 0.5f * Mathf.Cos(w * Mathf.PI), 0.004f, 0.996f);
        Stack(
            rings,
            sides,
            w =>
            {
                Vector2 s = Span(W(w)),
                    p = place(new Vector2((s.x + s.y) / 2f, Mathf.Lerp(lo, hi, W(w))));
                return new Vector3(p.x, p.y, z);
            },
            w =>
            {
                Vector2 s = Span(W(w));
                float h = (place(new Vector2(s.y, 0f)).x - place(new Vector2(s.x, 0f)).x) / 2f;
                return new Vector2(h, h * ratio);
            },
            light,
            shade
        );
    }

    public void Ball(Vector3 at, Vector3 r, float light, float shade, int n = 12) =>
        Stack(
            n,
            18,
            w => at + Vector3.up * (-Mathf.Cos(w * Mathf.PI) * r.y),
            w => new Vector2(r.x, r.z) * Mathf.Max(Mathf.Sin(w * Mathf.PI), 0.02f),
            light,
            shade
        );

    /// A tube through points. across: half width and half thickness. swing > 0: a strand that hangs in the wind, starting to move at `from`.
    public void Sweep(
        Vector3[] keys,
        Func<float, Vector2> across,
        Vector3 wide,
        float light,
        float shade,
        float swing = 0f,
        float phase = 0f,
        int steps = 14,
        int sides = 10,
        float from = 0f
    )
    {
        Vector3 P(float s)
        {
            float x = Mathf.Clamp01(s) * (keys.Length - 1);
            int i = Mathf.Min((int)x, keys.Length - 2);
            x -= i;
            Vector3 a = keys[Mathf.Max(i - 1, 0)],
                b = keys[i],
                d = keys[i + 1],
                e = keys[Mathf.Min(i + 2, keys.Length - 1)];
            return 0.5f
                * (
                    2f * b
                    + (d - a) * x
                    + (2f * a - 5f * b + 4f * d - e) * x * x
                    + (3f * b - a - 3f * d + e) * x * x * x
                );
        }
        float length = 0f;
        for (int i = 0; i < 40; i++)
            length += (P((i + 1) / 40f) - P(i / 40f)).magnitude;
        Begin();
        int first = v.Count;
        for (int j = 0; j <= steps; j++)
        {
            float s = j / (float)steps;
            Vector3 d = (P(s + 0.02f) - P(s - 0.02f)).normalized,
                y = Vector3.Cross(d, wide).normalized,
                x = Vector3.Cross(y, d);
            Vector2 h = across(s);
            for (int i = 0; i < sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                Add(
                    P(s) + x * Mathf.Cos(a) * h.x + y * Mathf.Sin(a) * h.y,
                    Tone(light, shade, Mathf.Clamp01((s - from) / (1f - from)), swing),
                    new Vector2(length * (1f - from), phase)
                );
            }
        }
        for (int j = 0; j < steps; j++)
            Ring(first + j * sides, first + (j + 1) * sides, sides);
        for (int i = 1; i + 1 < sides; i++)
        {
            int e = first + steps * sides;
            t.AddRange(new[] { first, first + i + 1, first + i, e, e + i, e + i + 1 });
        }
        End();
    }

    /// An open sheet, given by a function of two parameters; around: closes on itself.
    public void Sheet(
        int nx,
        int ny,
        bool around,
        Func<float, float, Vector3> at,
        Func<float, float, bool> keep,
        float light,
        float shade,
        float swing = 0f,
        float length = 0f,
        Func<float, float> phase = null
    )
    {
        Begin();
        int first = v.Count,
            w = around ? nx : nx + 1;
        for (int j = 0; j <= ny; j++)
        for (int i = 0; i < w; i++)
        {
            float a = i / (float)nx,
                b = j / (float)ny;
            Add(
                at(a, b),
                Tone(light, shade, b, swing),
                new Vector2(length, phase == null ? 0f : phase(a))
            );
        }
        for (int j = 0; j < ny; j++)
        for (int i = 0; i < nx; i++)
        {
            if (keep != null && !keep((i + 0.5f) / nx, (j + 0.5f) / ny))
                continue;
            int a = first + j * w + i,
                b = first + j * w + (i + 1) % w;
            if (!around)
                b = a + 1;
            t.AddRange(new[] { a, a + w, b + w, a, b + w, b });
        }
        End();
    }

    public Mesh Build(string name)
    {
        Mesh m = new Mesh { name = name };
        m.SetVertices(v);
        m.SetColors(c);
        m.SetUVs(0, u);
        m.SetTriangles(t, 0);
        m.RecalculateNormals();
        m.RecalculateBounds();
        Bounds b = m.bounds;
        b.Expand(0.8f);
        m.bounds = b;
        return m;
    }

    /// The outlines of the site: M, C, L and Z, in centimetres.
    public static List<Vector2> Path(string d)
    {
        List<Vector2> o = new List<Vector2>();
        Vector2 p = Vector2.zero;
        int i = 0;
        float N()
        {
            while (d[i] == ' ' || d[i] == ',')
                i++;
            int k = i;
            if (d[i] == '-')
                i++;
            while (i < d.Length && (char.IsDigit(d[i]) || d[i] == '.'))
                i++;
            return float.Parse(d.Substring(k, i - k), CultureInfo.InvariantCulture) / 100f;
        }
        while (i < d.Length)
        {
            char k = d[i++];
            if (k == 'M' || k == 'L')
            {
                p = new Vector2(N(), N());
                o.Add(p);
            }
            else if (k == 'C')
            {
                Vector2 a = p,
                    b = new Vector2(N(), N()),
                    e = new Vector2(N(), N()),
                    f = new Vector2(N(), N());
                for (int q = 1; q <= 14; q++)
                {
                    float s = q / 14f,
                        r = 1f - s;
                    o.Add(r * r * r * a + 3f * r * r * s * b + 3f * r * s * s * e + s * s * s * f);
                }
                p = f;
            }
        }
        return o;
    }
}
