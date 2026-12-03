using IPA;
using System;
using IPALogger = IPA.Logging.Logger;

namespace FluxerSongRequests
{
    /// <summary>
    /// Adds Fluxer as a chat service for BeatSaberPlus (ChatPlexSDK). Nothing in BeatSaberPlus is modified:
    /// ChatPlexSDK has a public hook for extra chat services, and every BeatSaberPlus module that reads chat
    /// (ChatRequest, Chat, ChatIntegrations...) then also reads Fluxer.
    /// </summary>
    [Plugin(RuntimeOptions.SingleStartInit)]
    public class Plugin
    {
        internal static FluxerService Service { get; private set; }

        [Init]
        public Plugin(IPALogger p_Logger)
        {
            Log.InfoSink    = p_Logger.Info;
            Log.WarningSink = p_Logger.Warn;
            Log.ErrorSink   = p_Logger.Error;
            Log.DebugSink   = p_Logger.Debug;

            /// Must happen before BeatSaberPlus starts its chat services, which it does in its own OnStart.
            /// BSIPA runs every [Init] before any [OnStart], so registering here is always in time.
            try
            {
                Service = new FluxerService();
                CP_SDK.Chat.Service.RegisterExternalService(Service);
                Log.Info("Fluxer chat service registered");
            }
            catch (Exception l_Exception)
            {
                Log.Error("Failed to register the Fluxer chat service");
                Log.Error(l_Exception);
            }
        }

        [OnStart]
        public void OnApplicationStart()
        {
        }

        [OnExit]
        public void OnApplicationQuit()
        {
            /// ChatPlexSDK stops the services it started; this covers a game exit before that happened
            try { Service?.Stop(); }
            catch { }
        }
    }
}
