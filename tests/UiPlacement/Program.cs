using ArtifactLoadoutPrototype;

int passed = 0;
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
void Run(string name, Action check)
{
    check(); passed++; Console.WriteLine("PASS " + name);
}
UiBox Cell(float x, float y) => new(x - 40, y - 40, x + 40, y + 40);
UiBox Group((float X, float Y, string Source) p) => new(p.X - 40, p.Y - 14, p.X + 40, p.Y + 14);
bool Overlaps(UiBox a, UiBox b) => a.MinX < b.MaxX && a.MaxX > b.MinX && a.MinY < b.MaxY && a.MaxY > b.MinY;
void Inside(UiBox group, UiBox host)
{
    Check(group.MinX >= host.MinX + 3.99f && group.MaxX <= host.MaxX - 3.99f &&
        group.MinY >= host.MinY + 3.99f && group.MaxY <= host.MaxY - 3.99f, "Group outside host margins");
}
var host = new UiBox(-186.5388f, -233.495f, 186.5388f, 233.495f);
var left = Cell(-111.7f, 192.812f);
var right = Cell(105.2f, 192.812f);
var equipment = new UiBox(-151.7f, -238.8f, 145.2f, 232.812f);
Run("Shipped hero scene gap avoids all 14 equipment cells", () =>
{
    var position = UiPlacement.Choose(host, left, right, equipment, 80, 28);
    var group = Group(position);
    Check(position.Source == "slot gap", "Expected actual top slot gap");
    Inside(group, host);
    // Coordinates read from level51 heroUI RectTransforms, not inferred pixels.
    var centers = new (float X, float Y)[] {
        (105.2f,192.812f),(-111.7f,192.812f),(-2.1f,161.312f),
        (-111.7f,79.42f),(-2.1f,79.42f),(105.2f,79.42f),
        (-111.7f,-2),(-2.1f,-2),(105.2f,-2),
        (-111.7f,-115.98f),(105.2f,-115.98f),
        (-111.7f,-198.8f),(-2.1f,-198.8f),(105.2f,-198.8f)
    };
    foreach (var center in centers) Check(!Overlaps(group, Cell(center.X, center.Y)), "Selector overlaps an equipment slot");
});
Run("Swapped left/right references retain identical position", () =>
{
    Check(UiPlacement.Choose(host, left, right, equipment, 80, 28) ==
        UiPlacement.Choose(host, right, left, equipment, 80, 28), "Position changed with slot enumeration order");
});
Run("Missing or narrow gap falls back inside equipment area", () =>
{
    var position = UiPlacement.Choose(host, Cell(-40, 50), Cell(40, 50), equipment, 80, 28);
    Check(position.Source == "equipment top", "Expected safe fallback");
    Inside(Group(position), host);
});
Run("Layout with missing and invalid slot bounds uses canvas", () =>
{
    var position = UiPlacement.Choose(host, new UiBox(float.NaN, 0, 1, 1), null, null, 80, 28);
    Check(position.Source == "canvas top", "Invalid geometry was accepted");
    Inside(Group(position), host);
});
Run("Out of view slot coordinates cannot move group off canvas", () =>
{
    var position = UiPlacement.Choose(host, Cell(10000, -20000), Cell(11000, -20000), equipment, 80, 28);
    Inside(Group(position), host);
});
Run("Uninitialized canvas must wait rather than place at origin", () =>
{
    bool rejected = false;
    try { UiPlacement.Choose(new UiBox(0, 0, 0, 0), left, right, equipment, 80, 28); }
    catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Zero-size canvas accepted");
});
Run("1000 deterministic viewport and anchor variations remain in bounds", () =>
{
    var random = new Random(26640613);
    for (int i = 0; i < 1000; i++)
    {
        float x = random.Next(-2000, 2000), y = random.Next(-2000, 2000);
        var viewport = new UiBox(x, y, x + random.Next(88, 4000), y + random.Next(36, 2160));
        var a = Cell(random.Next(-5000, 5000), random.Next(-5000, 5000));
        var b = Cell(random.Next(-5000, 5000), random.Next(-5000, 5000));
        Inside(Group(UiPlacement.Choose(viewport, a, b, equipment, 80, 28)), viewport);
    }
});
Console.WriteLine($"{passed}/7 placement checks passed; 1000 viewport cases.");
