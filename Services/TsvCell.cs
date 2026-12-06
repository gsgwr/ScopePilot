namespace ScopePilot.Services;

// Work sheets are opened in spreadsheet programs. Keep each cell on one line and never let
// document or model text that starts with =, +, - or @ be evaluated as a formula.
internal static class TsvCell
{
    public static string Clean(string? value)
    {
        var cell = (value ?? string.Empty).Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        return cell.TrimStart() is ['=' or '+' or '-' or '@', ..] ? "'" + cell : cell;
    }
}
