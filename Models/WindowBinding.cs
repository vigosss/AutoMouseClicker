using System.Text.Json.Serialization;
using Ming_AutoClicker.Services;

namespace Ming_AutoClicker.Models;

/// <summary>Persistent window identity. Native handles only pin the live selection.</summary>
public sealed record WindowBinding
{
    public string Title { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string ProcessName { get; init; } = "";
    public double Dpi { get; init; } = 96;

    [JsonIgnore] public nint SelectedHandle { get; init; }

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrWhiteSpace(Title) && !string.IsNullOrWhiteSpace(ClassName)
        && !string.IsNullOrWhiteSpace(ProcessName) && Dpi is >= 48 and <= 960;

    public static WindowBinding From(ImageWindowInfo info) => new()
    {
        Title = info.Title, ClassName = info.ClassName, ProcessName = info.ProcessName,
        Dpi = info.Dpi, SelectedHandle = info.Handle
    };

    public override string ToString() => $"{Title} · {ProcessName}";
}
