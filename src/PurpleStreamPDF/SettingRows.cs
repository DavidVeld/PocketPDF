using System.ComponentModel;

namespace PurpleStreamPDF;

/// <summary>
/// One line of a settings list: what it sets and its value, edited in the list by the template for its kind
/// (SettingsWindow.xaml). OK hands each row's value to its save.
/// </summary>
public class SettingRow(string? group, string name, object? value, Action<object?>? save) : INotifyPropertyChanged
{
    object? _value = value;

    /// <summary>The heading it is listed under; null for none.</summary>
    public string? Group { get; } = group;
    public string Name { get; } = name;
    /// <summary>Shown when the mouse rests on the row.</summary>
    public string? Note { get; init; }

    public object? Value
    {
        get => _value;
        set
        {
            _value = value;
            PropertyChanged?.Invoke(this, new(null)); // and whatever is worked out from it
        }
    }

    public void Save() => save?.Invoke(Value);

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>A button that does something straight away, not on OK.</summary>
public sealed class ButtonRow(string group, string name, string label, Action click) : SettingRow(group, name, null, null)
{
    public string Label { get; } = label;
    public void Click() => click();
}

/// <summary>A colour as "#RRGGBB", picked with the colour dialog.</summary>
public sealed class ColorRow(string group, string name, string color, Action<string> save)
    : SettingRow(group, name, color, value => save((string)value!));

/// <summary>A switch.</summary>
public sealed class CheckRow(string group, string name, bool on, Action<bool> save)
    : SettingRow(group, name, on, value => save(value is true));

/// <summary>One of a list, the current value among them even if it isn't one of the usual ones. <see cref="Format"/> shows each (null: as it is).</summary>
public sealed class ChoiceRow(string group, string name, IEnumerable<object> choices, object current, Action<object> save, string? format = null)
    : SettingRow(group, name, current, value => save(value!))
{
    public List<object> Choices { get; } = [.. choices.Append(current).Distinct()];
    public string? Format { get; } = format;
}

/// <summary>
/// A size in mm, picked from <see cref="Choices"/> or typed. <paramref name="none"/>, if given, is listed first and means 0.
/// <see cref="Mm"/> is null while what is typed isn't a size; the window checks before saving.
/// </summary>
public sealed class SizeRow(string group, string name, IEnumerable<double> choices, double current, Action<double> save, string? none = null)
    : SettingRow(group, name, Show(current, none), value => save(Read((string?)value, none) ?? current))
{
    public List<string> Choices { get; } = [.. none is null ? Array.Empty<string>() : [none], .. choices.Select(mm => Show(mm, null))];

    public double? Mm => Read(Value as string, none);

    static string Show(double mm, string? none) => mm == 0 && none != null ? none : mm.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);

    static double? Read(string? text, string? none) =>
        none != null && string.Equals(text?.Trim(), none, StringComparison.OrdinalIgnoreCase) ? 0 : PurpleStreamPDF.Core.SheetGrid.ParseMm(text ?? "");
}

/// <summary>A folder, or null for <see cref="Empty"/>; the reset button (<see cref="ResetLabel"/>) puts it back to null.</summary>
public sealed class FolderRow(string group, string name, string? folder, string empty, string resetLabel, Action<string?> save)
    : SettingRow(group, name, folder, value => save((string?)value))
{
    public string Empty { get; } = empty;
    public string ResetLabel { get; } = resetLabel;
    public string Shown => Value as string ?? Empty;
}

/// <summary>A command's letter shortcuts as typed, "CO, CC". Saved by the window, which checks them all together first.</summary>
public sealed class KeysRow(string id, string name, string keys) : SettingRow(null, name, keys, null)
{
    public string Id { get; } = id;
}
