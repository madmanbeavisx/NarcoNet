using BepInEx;
using BepInEx.Unity.IL2CPP;

namespace NarcoNet.Probe;

/// <summary>Has the ID of Fika's headless plugin, which is how NarcoNet knows a raid host.</summary>
[BepInPlugin("com.fika.headless", "Headless stand-in", "1.0.0")]
public sealed class Headless : BasePlugin
{
    public override void Load() { }
}
