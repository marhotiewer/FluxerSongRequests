// Minimal stand-in for BSIPA's IPA.Loader.dll: only what FluxerSongRequests's Plugin class uses, same names and signatures.
using System;

namespace IPA
{
    public enum RuntimeOptions { SingleStartInit, DynamicInit }

    [AttributeUsage(AttributeTargets.Class)]
    public sealed class PluginAttribute : Attribute { public PluginAttribute(RuntimeOptions p_Options) { } }

    [AttributeUsage(AttributeTargets.Constructor | AttributeTargets.Method)]
    public sealed class InitAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class OnStartAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class OnExitAttribute : Attribute { }
}

namespace IPA.Logging
{
    public abstract class Logger
    {
        public abstract void Log(string p_Level, string p_Message);
        public void Info(string p_Message)  => Log("Info", p_Message);
        public void Warn(string p_Message)  => Log("Warn", p_Message);
        public void Error(string p_Message) => Log("Error", p_Message);
        public void Debug(string p_Message) => Log("Debug", p_Message);
    }
}
