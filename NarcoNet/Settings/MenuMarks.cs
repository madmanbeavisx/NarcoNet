using System.Reflection;

using BepInEx.Configuration;

using NarcoNet.Utilities.Settings;

using UnityEngine;

namespace NarcoNet.Settings;

/// <summary>
///     Marks settings for the Configuration Manager, and takes the marks away again. A mark is a new
///     description in place of the old one, which is never changed: settings without a description all
///     share one.
/// </summary>
internal sealed class MenuMarks(Action<ConfigEntryBase> drawGreyed, Action<string> log)
{
    private const string HiddenTag = "Hidden";

    /// <summary>BepInEx offers no way to set a description after the setting was made.</summary>
    private static readonly FieldInfo? DescriptionField = typeof(ConfigEntryBase).GetField(
        $"<{nameof(ConfigEntryBase.Description)}>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly Dictionary<ConfigEntryBase, (ConfigDescription? Old, MenuChoice Choice)> _marked = [];
    private bool _hasFailed;

    /// <summary>Marks one mod's settings. Those without a rule get the file's choice.</summary>
    public void Use(ModSettings mod, IReadOnlyList<SettingRule> rules, MenuChoice forTheFile)
    {
        try
        {
            Dictionary<(string, string), MenuChoice> choices = [];
            foreach (SettingRule rule in rules)
            {
                choices[(rule.Section, rule.Key)] = rule.Menu;
            }

            // A copy, since a mod may add settings on another thread.
            foreach (ConfigDefinition definition in mod.Config.Keys.ToList())
            {
                Mark(mod.Config[definition], choices.GetValueOrDefault((definition.Section, definition.Key), forTheFile));
            }
        }
        catch (Exception e) when (!_hasFailed)
        {
            _hasFailed = true;
            log($"NarcoNet: the F12 menu cannot be changed, the values still apply: {e.Message}");
        }
        catch (Exception)
        {
            // Said once already.
        }
    }

    /// <summary>A greyed setting. The menu's own "read only" cannot be told apart by looking.</summary>
    public static void DrawGreyed(ConfigEntryBase setting)
    {
        Color before = GUI.color;
        GUI.color = Color.gray;
        GUILayout.Label($"{setting.GetSerializedValue()}  (set by the server)", GUILayout.ExpandWidth(true));
        GUI.color = before;
    }

    private void Mark(ConfigEntryBase setting, MenuChoice choice)
    {
        bool isMarked = _marked.TryGetValue(setting, out (ConfigDescription? Old, MenuChoice Choice) mark);
        if (choice == (isMarked ? mark.Choice : MenuChoice.Shown))
        {
            return;
        }

        FieldInfo field = DescriptionField ?? throw new MissingFieldException("This BepInEx stores descriptions differently.");
        ConfigDescription? old = isMarked ? mark.Old : setting.Description;
        if (choice == MenuChoice.Shown)
        {
            field.SetValue(setting, old);
            _marked.Remove(setting);
            return;
        }

        object tag = choice == MenuChoice.Hidden
            ? HiddenTag
            : new ConfigurationManagerAttributes { CustomDrawer = drawGreyed, HideDefaultButton = true, ReadOnly = true };

        // Last, so that it wins over what the mod asked for.
        field.SetValue(setting, new ConfigDescription(old?.Description ?? "", old?.AcceptableValues, [.. old?.Tags ?? [], tag]));
        _marked[setting] = (old, choice);
    }
}
