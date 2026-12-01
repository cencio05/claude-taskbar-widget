using System.Drawing;
using System.Text.Json;

namespace ClaudeTaskbar;

/// <summary>
/// User-editable settings read from config.jsonc (JSON with comments). The widget re-reads the file
/// a couple of seconds after it is saved; if it contains an error the previous values are kept and
/// the error is shown in the widget's tooltip.
/// </summary>
internal sealed class WidgetConfig
{
    public string FilePath { get; private set; }
    public string Error { get; private set; }

    public int RefreshSeconds { get; private set; } = 60;
    public int MaxRetryMinutes { get; private set; } = 15;

    public Color Normal { get; private set; } = Color.FromArgb(0x25, 0x7D, 0xE0);
    public Color Warning { get; private set; } = Color.FromArgb(0xE8, 0xA3, 0x3D);
    public Color Critical { get; private set; } = Color.FromArgb(0xE8, 0x48, 0x4D);
    public Color? Track { get; private set; } // null = automatic, follows the taskbar theme

    public double WarningFrom { get; private set; } = 70;
    public double CriticalFrom { get; private set; } = 90;

    public static readonly WidgetConfig Default = new();

    public Color ColorFor(double pct) => pct >= CriticalFrom ? Critical : pct >= WarningFrom ? Warning : Normal;

    public static WidgetConfig Load(string path, WidgetConfig previous)
    {
        var c = new WidgetConfig { FilePath = path };
        if (path == null || !File.Exists(path)) return c;
        try
        {
            var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            using var doc = JsonDocument.Parse(File.ReadAllText(path), options);
            var root = doc.RootElement;

            if (root.TryGetProperty("aggiornamentoSecondi", out var v)) c.RefreshSeconds = Math.Clamp(Int(v, "aggiornamentoSecondi"), 30, 3600);
            if (root.TryGetProperty("riprovaDopoErroreMaxMinuti", out v)) c.MaxRetryMinutes = Math.Clamp(Int(v, "riprovaDopoErroreMaxMinuti"), 1, 120);

            if (root.TryGetProperty("colori", out var colors))
            {
                if (colors.TryGetProperty("normale", out v)) c.Normal = ParseColor(v, "normale");
                if (colors.TryGetProperty("attenzione", out v)) c.Warning = ParseColor(v, "attenzione");
                if (colors.TryGetProperty("critico", out v)) c.Critical = ParseColor(v, "critico");
                if (colors.TryGetProperty("sfondoBarra", out v)) c.Track = v.ValueKind == JsonValueKind.Null ? null : ParseColor(v, "sfondoBarra");
            }

            if (root.TryGetProperty("soglie", out var thresholds))
            {
                if (thresholds.TryGetProperty("attenzione", out v)) c.WarningFrom = Math.Clamp(Num(v, "soglie.attenzione"), 0, 100);
                if (thresholds.TryGetProperty("critico", out v)) c.CriticalFrom = Math.Clamp(Num(v, "soglie.critico"), 0, 100);
            }
            if (c.CriticalFrom < c.WarningFrom)
                throw new FormatException("la soglia «critico» deve essere maggiore o uguale a «attenzione»");
            return c;
        }
        catch (Exception ex)
        {
            var keep = (WidgetConfig)(previous ?? Default).MemberwiseClone();
            keep.FilePath = path;
            keep.Error = ex is JsonException je && je.LineNumber is long line
                ? $"errore di scrittura alla riga {line + 1} (controlla virgole, virgolette e parentesi)"
                : ex.Message;
            Log.Write("config error: " + keep.Error);
            return keep;
        }
    }

    static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var i) ? i
            : throw new FormatException($"«{name}» deve essere un numero intero");

    static double Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Number ? e.GetDouble()
            : throw new FormatException($"«{name}» deve essere un numero");

    static Color ParseColor(JsonElement e, string name)
    {
        var s = e.ValueKind == JsonValueKind.String ? e.GetString()?.Trim() : null;
        try
        {
            if (!string.IsNullOrEmpty(s))
            {
                var color = ColorTranslator.FromHtml(s); // "#RRGGBB", "#RGB" or a name like "red"
                if (color.A > 0 || s.StartsWith('#')) return Color.FromArgb(255, color);
            }
        }
        catch { }
        throw new FormatException($"colore non valido per «{name}»: usa il formato \"#RRGGBB\", per esempio \"#257DE0\"");
    }
}
