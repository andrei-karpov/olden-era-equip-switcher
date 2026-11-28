namespace ArtifactLoadoutPrototype;

internal readonly record struct UiBox(float MinX, float MinY, float MaxX, float MaxY)
{
    public float Width => MaxX - MinX;
    public float Height => MaxY - MinY;
    public float CenterX => (MinX + MaxX) / 2;
    public float CenterY => (MinY + MaxY) / 2;
    public bool Valid => float.IsFinite(MinX) && float.IsFinite(MinY) && float.IsFinite(MaxX) && float.IsFinite(MaxY) && Width > 0 && Height > 0;
    public bool CanContain(float width, float height) => Valid && Width >= width && Height >= height;
    public UiBox Union(UiBox other) => new(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY), Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));
}

internal static class UiPlacement
{
    public static (float X, float Y, string Source) Choose(UiBox host, UiBox? left, UiBox? right, UiBox? equipment, float width, float height)
    {
        const float margin = 4;
        if (!host.CanContain(width + margin * 2, height + margin * 2))
            throw new InvalidOperationException("Canvas формы героя ещё не получил подходящие размеры.");
        float x = equipment is { Valid: true } area ? area.CenterX : host.CenterX;
        float y = equipment is { Valid: true } gear ? gear.MaxY - height / 2 - margin : host.MaxY - height / 2 - margin;
        string source = equipment is { Valid: true } ? "equipment top" : "canvas top";
        if (left is { Valid: true } a && right is { Valid: true } b)
        {
            if (a.CenterX > b.CenterX) (a, b) = (b, a);
            if (b.MinX - a.MaxX >= width + margin)
            {
                x = (a.MaxX + b.MinX) / 2;
                y = Math.Min(a.MaxY, b.MaxY) - height / 2 - 2;
                source = "slot gap";
            }
        }
        x = Math.Clamp(x, host.MinX + width / 2 + margin, host.MaxX - width / 2 - margin);
        y = Math.Clamp(y, host.MinY + height / 2 + margin, host.MaxY - height / 2 - margin);
        return (x, y, source);
    }
}
