using CP_SDK.Chat;
using CP_SDK.Chat.Interfaces;
using CP_SDK.Chat.Services.Twitch;
using System;
using System.Linq;
using System.Reflection;

namespace FluxerSongRequests
{
    /// <summary>
    /// Off switch for BeatSaberPlus' built-in Twitch chat.
    ///
    /// BeatSaberPlus always starts Twitch and checks its token, even when you never set one, so without Twitch
    /// the in-game chat shows "Your Twitch token is invalid/expired" at every start. In ChatPlexSDK (same code
    /// in BS+ 6.3.3 to 6.4.5) Twitch connects, and posts that error, only from the result of that token check:
    /// TwitchService.HelixAPI_OnTokenValidate, subscribed to the public TwitchHelix.OnTokenValidate event.
    /// Twitch also posts "No channel configured" on every save of the settings page when no Twitch channel is set,
    /// connected or not.
    ///
    /// Turning Twitch off therefore:
    ///  - unsubscribes that token check handler, so Twitch never connects;
    ///  - takes Twitch's system message subscribers (the chat multiplexer) out of its public
    ///    m_OnSystemMessageCallbacks table, so nothing Twitch says reaches the in-game chat.
    /// Twitch stays registered, so BS+ modules that look it up keep working. Turning it back on restores both.
    /// </summary>
    internal static class TwitchSwitch
    {
        private const string HANDLER_NAME = "HelixAPI_OnTokenValidate";

        private static readonly object  s_Lock      = new object();
        private static bool             s_TurnedOff = false;
        private static Action<IChatService, string> s_MutedSystemMessageCallbacks = null;

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>
        /// When BeatSaberPlus starts its chat services. It starts Twitch just before Fluxer, and Twitch's token
        /// check needs a web request, so the handler is gone before the answer comes back.
        /// </summary>
        internal static void ApplyOnStart()
            => Apply(p_Restart: false);

        /// <summary>
        /// After the setting changed on the settings page: restart Twitch so it disconnects, or checks its token
        /// again and connects. BeatSaberPlus restarts Twitch the same way when its token changes.
        /// </summary>
        internal static void ApplyNow()
            => Apply(p_Restart: true);

        internal static void ResetForTests()
        {
            lock (s_Lock)
            {
                s_TurnedOff                     = false;
                s_MutedSystemMessageCallbacks   = null;
            }
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private static void Apply(bool p_Restart)
        {
            lock (s_Lock)
            {
                var l_TurnOff = !FluxerConfig.Instance.TwitchEnabled;
                if (l_TurnOff == s_TurnedOff)
                    return;

                var l_Twitch    = CP_SDK.Chat.Service.Multiplexer?.Services?.OfType<TwitchService>().FirstOrDefault();
                var l_Handler   = l_Twitch?.HelixAPI != null ? TokenValidateHandler(l_Twitch) : null;
                if (l_Handler == null)
                {
                    Log.Warning("Couldn't find BeatSaberPlus' Twitch chat, so Twitch can't be turned " + (l_TurnOff ? "off" : "on"));
                    return;
                }

                if (l_TurnOff)
                {
                    l_Twitch.HelixAPI.OnTokenValidate -= l_Handler;

                    if (l_Twitch.m_OnSystemMessageCallbacks.TryRemove(l_Twitch, out var l_Callbacks))
                        s_MutedSystemMessageCallbacks = l_Callbacks;
                }
                else
                {
                    l_Twitch.HelixAPI.OnTokenValidate += l_Handler;

                    if (s_MutedSystemMessageCallbacks != null)
                        l_Twitch.m_OnSystemMessageCallbacks.AddAction(l_Twitch, s_MutedSystemMessageCallbacks);
                    s_MutedSystemMessageCallbacks = null;
                }

                s_TurnedOff = l_TurnOff;
                Log.Info(l_TurnOff ? "Twitch is turned off: it won't connect or post in chat" : "Twitch is turned on");

                if (p_Restart)
                {
                    l_Twitch.Stop();
                    l_Twitch.Start();
                }
            }
        }

        private static Action<bool, Helix_TokenValidate, string> TokenValidateHandler(TwitchService p_Twitch)
        {
            var l_Method = typeof(TwitchService).GetMethod(
                HANDLER_NAME,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(bool), typeof(Helix_TokenValidate), typeof(string) },
                null);

            if (l_Method == null)
                return null;

            return (Action<bool, Helix_TokenValidate, string>)Delegate.CreateDelegate(typeof(Action<bool, Helix_TokenValidate, string>), p_Twitch, l_Method, false);
        }
    }
}
