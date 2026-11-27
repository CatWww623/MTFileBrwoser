namespace MTFileBrowser.Core;
public sealed class CustomPalette
{
    public int ColorCount { get; set; } = 2;
    public List<string> Colors { get; set; } = ["#9DDCC8", "#B9B5EB", "#F2C3DB"];

    public CustomPalette Copy() => new()
    {
        ColorCount = ColorCount,
        Colors = [..Colors]
    };
}
