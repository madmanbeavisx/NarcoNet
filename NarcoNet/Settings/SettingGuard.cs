using System.Collections.Concurrent;

using BepInEx.Configuration;

using NarcoNet.Utilities.Settings;

namespace NarcoNet.Settings;

/// <summary>
///     Puts the locked settings of one mod back when they are changed. BepInEx tells of every change,
///     also of settings that the mod adds later.
/// </summary>
internal sealed class SettingGuard
{
    /// <summary>How often a value is put back when the mod answers with one of its own.</summary>
    private const int Tries = 3;

    private readonly ModSettings _mod;
    private readonly Action<string> _log;

    /// <summary>Settings being put back. That is a change too, and must not be answered again.</summary>
    private readonly ConcurrentDictionary<ConfigDefinition, bool> _busy = new();
    private readonly ConcurrentDictionary<ConfigDefinition, bool> _noted = new();

    /// <summary>Replaced as a whole, since a mod may change its settings on any thread.</summary>
    private volatile Dictionary<ConfigDefinition, SettingRule> _locked = [];

    private int _seen;

    public SettingGuard(ModSettings mod, Action<string> log)
    {
        _mod = mod;
        _log = log;
        mod.Config.SettingChanged += (_, change) => Keep(change.ChangedSetting, isChange: true);
    }

    public ModSettings Mod => _mod;

    public void Use(IReadOnlyList<SettingRule> locked)
    {
        var rules = new Dictionary<ConfigDefinition, SettingRule>();
        foreach (SettingRule rule in locked)
        {
            if (BepInExSettings.Definition(rule) is { } definition)
            {
                rules[definition] = rule;
            }
        }

        _locked = rules;
        KeepAll();
    }

    /// <summary>Keeps settings that the mod added since the last time.</summary>
    public void LookAgain()
    {
        if (_mod.Config.Count != _seen)
        {
            KeepAll();
        }
    }

    private void KeepAll()
    {
        _seen = _mod.Config.Count;
        foreach (ConfigDefinition definition in _locked.Keys)
        {
            if (_mod.Config.ContainsKey(definition))
            {
                Keep(_mod.Config[definition], isChange: false);
            }
        }
    }

    private void Keep(ConfigEntryBase setting, bool isChange)
    {
        ConfigDefinition definition = setting.Definition;
        if (!_locked.TryGetValue(definition, out SettingRule? rule) || !_busy.TryAdd(definition, true))
        {
            return;
        }

        try
        {
            string value = setting.AsWritten(rule.Value!);
            bool isOther = setting.GetSerializedValue() != value;
            for (int i = 0; i < Tries && setting.GetSerializedValue() != value; i++)
            {
                setting.SetSerializedValue(value);
            }

            if (isOther && isChange)
            {
                Note(definition, "is set by the server.");
            }
        }
        catch (Exception e)
        {
            Note(definition, $"could not be set to the server's value: {e.Message}");
        }
        finally
        {
            _busy.TryRemove(definition, out _);
        }
    }

    private void Note(ConfigDefinition setting, string what)
    {
        if (_noted.TryAdd(setting, true))
        {
            _log($"NarcoNet: '{setting.Key}' of {_mod.Mod} {what}");
        }
    }
}
