using System.Reflection;

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

using UnityEngine;

namespace NarcoNet.Probe;

/// <summary>
///     Writes to the log which settings a real mod started with, tries to change a locked one, and
///     takes a picture of the F12 menu.
/// </summary>
[BepInPlugin("com.madmanbeavis.narconet.probe", "AAA Probe", "1.0.0")]
[BepInDependency("com.mpstark.dynamicmaps")] // So that it is loaded after it.
public sealed class Probe : BasePlugin
{
    internal static ManualLogSource Out { get; private set; } = null!;
    internal static ConfigEntry<int> Number { get; private set; } = null!;

    public override void Load()
    {
        Out = Log;
        ConfigFile maps = ((BasePlugin)IL2CPPChainloader.Instance.Plugins["com.mpstark.dynamicmaps"].Instance).Config;
        Log.LogInfo($"PROBE loaded with bosses={Find(maps, "Show Boss Markers").GetSerializedValue()} "
            + $"corner={Find(maps, "Mini-map position").GetSerializedValue()}");

        Config.Bind("Section", "Plain", true);
        Number = Config.Bind("Section", "Locked number", 5, new ConfigDescription("text", new AcceptableValueRange<int>(0, 9)));
        Config.Bind("Section", "Hidden one", true);
        AddComponent<Steps>();
    }

    private static ConfigEntryBase Find(ConfigFile config, string key) => config.First(entry => entry.Key.Key == key).Value;
}

[BepInPlugin("com.madmanbeavis.narconet.hiddenprobe", "AAB Hidden probe", "1.0.0")]
public sealed class HiddenProbe : BasePlugin
{
    public override void Load() => Config.Bind("Section", "One", true);
}

/// <summary>What happens once the game shows its first screen.</summary>
public sealed class Steps(IntPtr pointer) : MonoBehaviour(pointer)
{
    private float _time;
    private int _done;

    public void Update()
    {
        _time += Time.unscaledDeltaTime;
        if (_done == 0 && _time > 8)
        {
            _done = 1;
            Probe.Number.Value = 3;
            Probe.Out.LogInfo($"PROBE locked number is {Probe.Number.Value} after a change to 3");

            object menu = IL2CPPChainloader.Instance.Plugins["com.bepis.bepinex.configurationmanager"].Instance;
            menu.GetType().GetProperty("DisplayingWindow", BindingFlags.Instance | BindingFlags.Public)!.SetValue(menu, true);
        }

        if (_done == 1 && _time > 11)
        {
            _done = 2;
            ScreenCapture.CaptureScreenshot(Environment.GetEnvironmentVariable("NARCONET_SHOT"));
        }

        if (_done == 2 && _time > 13)
        {
            _done = 3;
            Probe.Out.LogInfo("PROBE done");
        }
    }
}
