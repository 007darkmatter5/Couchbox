namespace Couchbox.Apps.Home;

/// <summary>The small line pictures on the tiles, drawn inline (the kiosk has no icon font).</summary>
public static class HomeIcons
{
    public static string Svg(HaKind kind)
    {
        var path = kind switch
        {
            HaKind.Light => "<path d=\"M9 18h6M10 21h4M12 3a6 6 0 0 0-3.5 10.9c.6.5 1 1.2 1 2.1h5c0-.9.4-1.6 1-2.1A6 6 0 0 0 12 3z\"/>",
            HaKind.Switch => "<path d=\"M9 3v5M15 3v5M6 8h12v3a6 6 0 0 1-12 0zM12 17v4\"/>",
            HaKind.Climate => "<path d=\"M14 14.8V5a2 2 0 0 0-4 0v9.8a4 4 0 1 0 4 0z\"/>",
            HaKind.Camera => "<path d=\"M3 8h4l2-3h6l2 3h4v11H3z\"/><circle cx=\"12\" cy=\"13\" r=\"3.4\"/>",
            HaKind.Scene => "<path d=\"M12 3l2.2 5.8L20 11l-5.8 2.2L12 19l-2.2-5.8L4 11l5.8-2.2z\"/>",
            HaKind.Script => "<path d=\"M8 5v14l11-7z\"/>",
            HaKind.Lock => "<path d=\"M6 11h12v9H6zM8.5 11V8a3.5 3.5 0 0 1 7 0v3\"/>",
            HaKind.Garage => "<path d=\"M3 21V9l9-6 9 6v12M7 21v-7h10v7M7 17h10\"/>",
            _ => "<path d=\"M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z\"/>",
        };
        return "<svg class=\"ic\" viewBox=\"0 0 24 24\" aria-hidden=\"true\">" + path + "</svg>";
    }
}
