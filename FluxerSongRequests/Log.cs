using System;

namespace FluxerSongRequests
{
    /// <summary>
    /// Tiny logging shim. The plugin routes it to the BSIPA logger; the test harness routes it to the console.
    /// </summary>
    internal static class Log
    {
        internal static Action<string> InfoSink    = _ => { };
        internal static Action<string> WarningSink = _ => { };
        internal static Action<string> ErrorSink   = _ => { };
        internal static Action<string> DebugSink   = _ => { };

        internal static void Info(string p_Message)    => InfoSink("[Fluxer] " + p_Message);
        internal static void Warning(string p_Message) => WarningSink("[Fluxer] " + p_Message);
        internal static void Error(string p_Message)   => ErrorSink("[Fluxer] " + p_Message);
        internal static void Debug(string p_Message)   => DebugSink("[Fluxer] " + p_Message);
        internal static void Error(Exception p_Exception) => ErrorSink("[Fluxer] " + p_Exception);
    }
}
