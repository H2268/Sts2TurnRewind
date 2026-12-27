using System;
using Godot;

namespace Sts2TurnRewind;

/// <summary>
/// Generates crisp, anti-aliased 64x64 vector-style icon textures using signed distance fields (SDF),
/// avoiding blurry system fonts or missing Unicode glyphs.
/// </summary>
internal static class IconFactory
{
    private static ImageTexture? _restartTurnIcon;
    private static ImageTexture? _prevTurnIcon;

    internal static ImageTexture GetRestartTurnIcon()
    {
        return _restartTurnIcon ??= RenderRestartTurnIcon(64);
    }

    internal static ImageTexture GetPrevTurnIcon()
    {
        return _prevTurnIcon ??= RenderPrevTurnIcon(64);
    }

    /// <summary>
    /// Renders a clean counter-clockwise circular arrow (Restart Current Turn).
    /// </summary>
    private static ImageTexture RenderRestartTurnIcon(int size)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float cx = size * 0.5f;
        float cy = size * 0.52f;
        float radius = size * 0.30f;
        float stroke = size * 0.065f;

        // Arrowhead at top-left end of the arc (angle ~ -140 deg, pointing counter-clockwise/down-left)
        float tipAngle = Mathf.DegToRad(-142f);
        Vector2 arcEnd = new(cx + Mathf.Cos(tipAngle) * radius, cy + Mathf.Sin(tipAngle) * radius);
        // Tangent in CCW direction (increasing angle in screen coords? Wait: screen Y is down, so CCW is DECREASING angle!)
        // In screen coords (Y down): angle 0 = right, 90 = down, -90 = up, 180/-180 = left.
        // We draw arc from +140 deg (bottom-left) clockwise? Wait: visually CCW arrow goes:
        // Start at bottom-left (+135 deg) -> bottom (+90) -> right (0) -> top (-90) -> top-left (-140 deg), pointing down-left!
        // Direction of decreasing angle at angle a is (sin(a), -cos(a)).
        Vector2 dir = new Vector2(Mathf.Sin(tipAngle), -Mathf.Cos(tipAngle)).Normalized();
        Vector2 perp = new(-dir.Y, dir.X);

        float headLen = size * 0.16f;
        float headHalfW = size * 0.12f;
        Vector2 pTip = arcEnd + dir * (headLen * 0.55f);
        Vector2 pBase = arcEnd - dir * (headLen * 0.45f);
        Vector2 pLeft = pBase + perp * headHalfW;
        Vector2 pRight = pBase - perp * headHalfW;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new(x + 0.5f, y + 0.5f);
                float dArc = SdfArc(p, new Vector2(cx, cy), radius, stroke, Mathf.DegToRad(-138f), Mathf.DegToRad(132f));
                float dTri = SdfTriangle(p, pTip, pLeft, pRight);
                float d = MathF.Min(dArc, dTri);

                float alpha = Mathf.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0.001f)
                {
                    img.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
        }

        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>
    /// Renders a clean double-chevron rewind icon (Previous Turn: ◀◀ with a crisp left bar |◀◀).
    /// </summary>
    private static ImageTexture RenderPrevTurnIcon(int size)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float cy = size * 0.5f;
        float h = size * 0.25f;

        // Left vertical stop bar
        Vector2 barCenter = new(size * 0.21f, cy);
        Vector2 barHalf = new(size * 0.042f, h * 0.92f);

        // First left-pointing triangle
        Vector2 t1Tip = new(size * 0.29f, cy);
        Vector2 t1Top = new(size * 0.54f, cy - h);
        Vector2 t1Bot = new(size * 0.54f, cy + h);

        // Second left-pointing triangle
        Vector2 t2Tip = new(size * 0.55f, cy);
        Vector2 t2Top = new(size * 0.80f, cy - h);
        Vector2 t2Bot = new(size * 0.80f, cy + h);

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new(x + 0.5f, y + 0.5f);
                float dBar = SdfRoundedBox(p - barCenter, barHalf, 2.0f);
                float d1 = SdfTriangle(p, t1Tip, t1Top, t1Bot) - 1.0f;
                float d2 = SdfTriangle(p, t2Tip, t2Top, t2Bot) - 1.0f;
                float d = MathF.Min(dBar, MathF.Min(d1, d2));

                float alpha = Mathf.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0.001f)
                {
                    img.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
        }

        return ImageTexture.CreateFromImage(img);
    }

    private static float SdfArc(Vector2 p, Vector2 center, float radius, float halfWidth, float startAngle, float endAngle)
    {
        Vector2 rel = p - center;
        float angle = MathF.Atan2(rel.Y, rel.X);

        // Arc covers [startAngle, endAngle] where startAngle < endAngle (both in [-pi, pi])
        if (angle >= startAngle && angle <= endAngle)
        {
            return MathF.Abs(rel.Length() - radius) - halfWidth;
        }

        // Distance to the two rounded end caps
        Vector2 capA = center + new Vector2(MathF.Cos(startAngle), MathF.Sin(startAngle)) * radius;
        Vector2 capB = center + new Vector2(MathF.Cos(endAngle), MathF.Sin(endAngle)) * radius;
        return MathF.Min((p - capA).Length(), (p - capB).Length()) - halfWidth;
    }

    private static float SdfRoundedBox(Vector2 p, Vector2 halfSize, float radius)
    {
        Vector2 q = new Vector2(MathF.Abs(p.X), MathF.Abs(p.Y)) - halfSize + new Vector2(radius, radius);
        float outside = new Vector2(MathF.Max(q.X, 0f), MathF.Max(q.Y, 0f)).Length();
        float inside = MathF.Min(MathF.Max(q.X, q.Y), 0f);
        return outside + inside - radius;
    }

    private static float SdfTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 e0 = b - a, e1 = c - b, e2 = a - c;
        Vector2 v0 = p - a, v1 = p - b, v2 = p - c;

        Vector2 pq0 = v0 - e0 * Mathf.Clamp(v0.Dot(e0) / e0.Dot(e0), 0f, 1f);
        Vector2 pq1 = v1 - e1 * Mathf.Clamp(v1.Dot(e1) / e1.Dot(e1), 0f, 1f);
        Vector2 pq2 = v2 - e2 * Mathf.Clamp(v2.Dot(e2) / e2.Dot(e2), 0f, 1f);

        float s = MathF.Sign(e0.X * e2.Y - e0.Y * e2.X);
        float d0 = pq0.Dot(pq0);
        float d1 = pq1.Dot(pq1);
        float d2 = pq2.Dot(pq2);

        float s0 = s * (v0.X * e0.Y - v0.Y * e0.X);
        float s1 = s * (v1.X * e1.Y - v1.Y * e1.X);
        float s2 = s * (v2.X * e2.Y - v2.Y * e2.X);

        float minD = MathF.Min(d0, MathF.Min(d1, d2));
        float minS = MathF.Min(s0, MathF.Min(s1, s2));

        return -MathF.Sqrt(minD) * MathF.Sign(minS);
    }
}
