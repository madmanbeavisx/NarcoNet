using BepInEx;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;

namespace NarcoNet.Probe;

/// <summary>Writes to the log which settings a real mod started with.</summary>
[BepInPlugin("com.madmanbeavis.narconet.probe", "Probe", "1.0.0")]
[BepInDependency("com.mpstark.dynamicmaps")] // So that it is loaded after it.
public sealed class Probe : BasePlugin
{
    public override void Load()
    {
        ConfigFile maps = ((BasePlugin)IL2CPPChainloader.Instance.Plugins["com.mpstark.dynamicmaps"].Instance).Config;
        Log.LogInfo($"PROBE loaded with bosses={Find(maps, "Show Boss Markers").GetSerializedValue()} "
            + $"corner={Find(maps, "Mini-map position").GetSerializedValue()}");
    }

    private static ConfigEntryBase Find(ConfigFile config, string key) => config.First(entry => entry.Key.Key == key).Value;
}
