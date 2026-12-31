using System.Reflection;

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;

using SPTushonka.Common.Http;

using UnityEngine;

namespace NarcoNet.Probe;

/// <summary>
///     Writes to the log which settings a real mod started with, tries to change a locked one, and
///     takes a picture of the F12 menu.
/// </summary>
[BepInPlugin("com.madmanbeavis.narconet.probe", "AAA Probe", "1.0.0")]
[BepInDependency("com.mpstark.dynamicmaps")] // So that it is loaded after them.
[BepInDependency("com.madmanbeavis.narconet")]
public sealed class Probe : BasePlugin
{
    internal static ManualLogSource Out { get; private set; } = null!;
    internal static ConfigEntry<int> Number { get; private set; } = null!;

    private static ConfigFile Maps => ((BasePlugin)IL2CPPChainloader.Instance.Plugins["com.mpstark.dynamicmaps"].Instance).Config;
    internal static ConfigEntryBase Bosses => Maps.First(entry => entry.Key.Key == "Show Boss Markers").Value;
    private static ConfigEntryBase Corner => Maps.First(entry => entry.Key.Key == "Mini-map position").Value;
    internal static string Values => $"bosses={Bosses.GetSerializedValue()} corner={Corner.GetSerializedValue()} number={Number.Value}";

    public override void Load()
    {
        Out = Log;
        Config.Bind("Section", "Plain", true);
        Number = Config.Bind("Section", "Locked number", 5, new ConfigDescription("text", new AcceptableValueRange<int>(0, 9)));
        Config.Bind("Section", "Hidden one", true);
        Log.LogInfo($"PROBE loaded {Values}");
        AddComponent<Steps>();
    }
}

[BepInPlugin("com.madmanbeavis.narconet.hiddenprobe", "AAB Hidden probe", "1.0.0")]
public sealed class HiddenProbe : BasePlugin
{
    public override void Load() => Config.Bind("Section", "One", true);
}

/// <summary>What happens once NarcoNet has finished, or has not for a while.</summary>
public sealed class Steps(IntPtr pointer) : MonoBehaviour(pointer)
{
    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private float _time;
    private int _done;

    public void Update()
    {
        _time += Time.unscaledDeltaTime;
        if (_done == 0 && _time > 5 && (Get(NarcoNet, "_pluginFinished") is true || _time > 60))
        {
            Next();
        }
        else if (_done == 1 && _time > 2)
        {
            Next();
            string same = Environment.GetCommandLineArgs().Contains($"-token={RequestHandler.SessionId}") ? "same" : "OTHER";
            object? window = Get(Get(NarcoNet, "_uiService")!, "IsAnyWindowActive");
            Probe.Out.LogInfo($"PROBE synced id={same} window={window} {Probe.Values}");

            Probe.Number.Value = 3;
            Probe.Bosses.SetSerializedValue("true");
            Probe.Out.LogInfo($"PROBE changed to 3 and true: {Probe.Values}");

            object menu = IL2CPPChainloader.Instance.Plugins["com.bepis.bepinex.configurationmanager"].Instance;
            menu.GetType().GetProperty("DisplayingWindow", All)!.SetValue(menu, true);
        }
        else if (_done == 2 && _time > 3)
        {
            Next();
            ScreenCapture.CaptureScreenshot(Environment.GetEnvironmentVariable("NARCONET_SHOT"));
        }
        else if (_done == 3 && _time > 2)
        {
            Next();
            Probe.Out.LogInfo("PROBE done");
        }
    }

    private static object NarcoNet => IL2CPPChainloader.Instance.Plugins["com.madmanbeavis.narconet"].Instance;

    private static object? Get(object from, string name) =>
        from.GetType().GetField(name, All)?.GetValue(from) ?? from.GetType().GetProperty(name, All)?.GetValue(from);

    private void Next()
    {
        _done++;
        _time = 0;
    }
}
