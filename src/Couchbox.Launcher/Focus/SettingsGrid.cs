namespace Couchbox.Launcher.Focus;

/// <summary>
/// The shape of the Settings tile grid, in one place so the TV page, its keys and its tests agree.
/// The TV shows 4 columns x 2 rows per page; the web page shows <see cref="WebPageSize"/> tiles per page.
/// Focus stays one absolute index into the Settings menu, so the page and the row and column are worked out
/// from it (nothing else has to remember which page is showing).
/// </summary>
public static class SettingsGrid
{
    public const int Columns = 4;
    public const int Rows = 2;
    public const int PageSize = Columns * Rows;

    /// <summary>Tiles per page on the computer's Settings page (3 columns x 2 rows, or 2 x 3 on a phone).</summary>
    public const int WebPageSize = 6;

    public static int PageOf(int index) => Math.Max(0, index) / PageSize;

    public static int PageCount(int count) => Math.Max(1, (count + PageSize - 1) / PageSize);

    public static int RowOf(int index) => Math.Max(0, index) % PageSize / Columns;

    public static int ColOf(int index) => Math.Max(0, index) % Columns;

    /// <summary>Same row and column on another page, clamped to the last tile that exists.</summary>
    public static int Landing(int page, int row, int col, int count) =>
        Math.Clamp((page * PageSize) + (row * Columns) + col, 0, Math.Max(0, count - 1));

    /// <summary>The page of the computer's Settings page that a tile (counted from 0) is on.</summary>
    public static int WebPageOf(int index) => Math.Max(0, index) / WebPageSize;

    public static int WebPageCount(int count) => Math.Max(1, (count + WebPageSize - 1) / WebPageSize);
}
