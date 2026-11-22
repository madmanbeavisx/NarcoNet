using BepInEx.Configuration;

namespace NarcoNet;

/// <summary>
///     Attributes for customizing BepInEx Configuration Manager behavior.
///
///     These must stay public <em>fields</em>. Configuration Manager reads them with
///     <c>GetFields()</c>, so a property is silently ignored — which is how the F12 labels and the
///     pinned-path drawer went missing.
/// </summary>
internal sealed class ConfigurationManagerAttributes
{
    /// <summary>
    ///     Delegate for custom hotkey drawer.
    /// </summary>
    public delegate void CustomHotkeyDrawerFunc(
        ConfigEntryBase setting,
        ref bool isCurrentlyAcceptingInput);

    /// <summary>
    ///     Show numeric range as a percentage slider (0-100).
    /// </summary>
    public bool? ShowRangeAsPercent;

    /// <summary>
    ///     Custom drawer function for rendering the config entry.
    /// </summary>
    public Action<ConfigEntryBase>? CustomDrawer;

    /// <summary>
    ///     Custom hotkey drawer function for rendering hotkey config entries.
    /// </summary>
    public CustomHotkeyDrawerFunc? CustomHotkeyDrawer;

    /// <summary>
    ///     Whether the setting is visible in the configuration manager.
    /// </summary>
    public bool? Browsable;

    /// <summary>
    ///     Category to group this setting under.
    /// </summary>
    public string? Category;

    /// <summary>
    ///     Default value to display for this setting.
    /// </summary>
    public object? DefaultValue;

    /// <summary>
    ///     Hide the "Default" button for resetting the value.
    /// </summary>
    public bool? HideDefaultButton;

    /// <summary>
    ///     Hide the setting name in the UI.
    /// </summary>
    public bool? HideSettingName;

    /// <summary>
    ///     Description text for this setting.
    /// </summary>
    public string? Description;

    /// <summary>
    ///     Display name for this setting (overrides the config key name).
    /// </summary>
    public string? DispName;

    /// <summary>
    ///     Sort order for this setting within its category.
    /// </summary>
    public int? Order;

    /// <summary>
    ///     Whether the setting is read-only and cannot be modified.
    /// </summary>
    public bool? ReadOnly;

    /// <summary>
    ///     Whether this is an advanced setting (may be hidden by default).
    /// </summary>
    public bool? IsAdvanced;

    /// <summary>
    ///     Function to convert the config value object to a string for display.
    /// </summary>
    public Func<object, string>? ObjToStr;

    /// <summary>
    ///     Function to parse a string input back to the config value object.
    /// </summary>
    public Func<string, object>? StrToObj;
}
