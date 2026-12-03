using CP_SDK.Chat;
using CP_SDK.Chat.Interfaces;
using CP_SDK.Chat.Services.Twitch;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace FluxerSongRequests
{
    /// <summary>
    /// Turns BeatSaberPlus' built-in Twitch chat on and off, and keeps what it posts in the in-game chat short.
    ///
    /// BeatSaberPlus always starts Twitch, even without a token, and Twitch then posts "Your Twitch token is
    /// invalid/expired" at every start and "No channel configured" on every save of the settings page.
    /// Everything used here is the same in ChatPlexSDK for BS+ 6.3.3 to 6.4.5:
    ///  - Twitch connects only from its token check result: TwitchService.HelixAPI_OnTokenValidate, subscribed to
    ///    the public TwitchHelix.OnTokenValidate event. Off = that handler is unsubscribed, so Twitch never connects.
    ///  - Twitch's system messages go through its public m_OnSystemMessageCallbacks table. At start the subscribers
    ///    there (the chat multiplexer) are moved behind Filter(): off = nothing passes; on = one clear notice when
    ///    the token or channel is missing instead of BS+'s repeated ones, and every other message once.
    /// Twitch stays registered either way, so BS+ modules that look it up keep working.
    /// </summary>
    internal static class TwitchControl
    {
        private const string HANDLER_NAME           = "HelixAPI_OnTokenValidate";
        /// <summary>Recognizes BeatSaberPlus' own messages that the setup notice replaces</summary>
        private const string BS_NO_CHANNEL_TEXT     = "No channel configured";
        private const string BS_INVALID_TOKEN_TEXT  = "token is invalid/expired";

        /// <summary>Overridable for tests</summary>
        internal static string SettingsFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ".ChatPlex", "TwitchSettings.json");

        private static readonly object  s_Lock                  = new object();
        private static TwitchService    s_Twitch                = null;
        private static Action<IChatService, string> s_Forward   = null;
        private static bool             s_TurnedOff             = false;
        private static readonly HashSet<string> s_Shown         = new HashSet<string>();
        private static string           s_SetupNotice           = null;
        private static string           s_KnownToken            = null;

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>
        /// When BeatSaberPlus starts its chat services. It starts Twitch just before Fluxer, and Twitch's token
        /// check needs a web request, so both hooks are in place before Twitch can say or do anything.
        /// </summary>
        internal static void OnServicesStarted()
        {
            string l_Notice;
            lock (s_Lock)
            {
                var l_Twitch = CP_SDK.Chat.Service.Multiplexer?.Services?.OfType<TwitchService>().FirstOrDefault();
                if (l_Twitch != null && l_Twitch == s_Twitch)
                    return;

                if (l_Twitch?.HelixAPI == null || TokenValidateHandler(l_Twitch) == null)
                {
                    Log.Warning("Couldn't find BeatSaberPlus' Twitch chat: the Twitch switch won't work");
                    return;
                }

                /// BeatSaberPlus re-creates its services when every module released them and one starts again:
                /// the new Twitch starts with its token check hooked, so begin from scratch
                s_Twitch        = l_Twitch;
                s_Forward       = null;
                s_TurnedOff     = false;
                s_SetupNotice   = null;
                s_KnownToken    = null;
                s_Shown.Clear();

                if (l_Twitch.m_OnSystemMessageCallbacks.TryRemove(l_Twitch, out var l_Subscribers))
                    s_Forward = l_Subscribers;
                l_Twitch.OnSystemMessage += Filter;

                /// Only the hook at start: Twitch hasn't heard back from its token check yet, no restart needed
                Switch(out _);
                l_Notice = NextSetupNotice();
            }

            Say(l_Notice);
        }

        /// <summary>
        /// After a save on the settings page. Twitch has already saved its own settings by then.
        /// </summary>
        internal static void OnSettingsSaved()
        {
            bool    l_Switched;
            string  l_Notice;
            lock (s_Lock)
            {
                if (s_Twitch == null)
                    return;

                Switch(out l_Switched);

                /// A new token gets a fresh start: its problems are worth hearing about again
                if (s_Twitch.OAuthToken != s_KnownToken)
                {
                    s_KnownToken = s_Twitch.OAuthToken;
                    s_Shown.Clear();
                }

                l_Notice = NextSetupNotice();
            }

            /// Outside the lock: Stop() waits for Twitch's own threads, which may be posting through Filter() right now.
            /// Restarting makes Twitch disconnect, or check its token again and connect. BeatSaberPlus restarts Twitch
            /// the same way when its token changes.
            if (l_Switched)
            {
                s_Twitch.Stop();
                s_Twitch.Start();
            }

            Say(l_Notice);
        }

        internal static void ResetForTests()
        {
            lock (s_Lock)
            {
                s_Twitch        = null;
                s_Forward       = null;
                s_TurnedOff     = false;
                s_SetupNotice   = null;
                s_KnownToken    = null;
                s_Shown.Clear();
            }
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>
        /// Hook or unhook Twitch's token check to match the setting. Every switch, and the start, begins with a
        /// clean slate of notices. Call with s_Lock held.
        /// </summary>
        private static void Switch(out bool p_Switched)
        {
            var l_TurnOff = !FluxerConfig.Instance.TwitchEnabled;
            p_Switched = l_TurnOff != s_TurnedOff;

            if (p_Switched)
            {
                var l_Handler = TokenValidateHandler(s_Twitch);
                if (l_TurnOff)  s_Twitch.HelixAPI.OnTokenValidate -= l_Handler;
                else            s_Twitch.HelixAPI.OnTokenValidate += l_Handler;

                s_TurnedOff = l_TurnOff;
            }

            if (p_Switched || s_KnownToken == null)
            {
                Log.Info(l_TurnOff ? "Twitch is off: it won't connect or post in chat" : "Twitch is on");

                s_SetupNotice   = null;
                s_KnownToken    = s_Twitch.OAuthToken ?? string.Empty;
                s_Shown.Clear();
            }
        }

        /// <summary>
        /// What's missing for Twitch to work, if that changed since it was last said; null when there's nothing new
        /// to say. Call with s_Lock held.
        /// </summary>
        private static string NextSetupNotice()
        {
            if (s_TurnedOff)
                return null;

            var l_HasToken      = !string.IsNullOrEmpty(s_Twitch.OAuthToken);
            var l_HasChannel    = HasChannel();

            string l_Notice = null;
            if (!l_HasToken && !l_HasChannel)   l_Notice = "Not set up yet: add your token and channel in the Twitch Settings card, or untick Twitch in Chat Platforms";
            else if (!l_HasToken)               l_Notice = "No token set: get one in the Twitch Settings card";
            else if (!l_HasChannel)             l_Notice = "No channel set: add yours in the Twitch Settings card";

            if (l_Notice == s_SetupNotice)
                return null;

            s_SetupNotice = l_Notice;
            return l_Notice;
        }

        /// <summary>
        /// A line in the in-game chat, shown by BeatSaberPlus as "[Twitch] ..."
        /// </summary>
        private static void Say(string p_Message)
        {
            if (p_Message == null)
                return;

            try { s_Forward?.Invoke(s_Twitch, p_Message); }
            catch (Exception l_Exception) { Log.Error(l_Exception); }
        }

        /// <summary>
        /// Everything Twitch posts in the in-game chat passes here
        /// </summary>
        private static void Filter(IChatService p_Service, string p_Message)
        {
            lock (s_Lock)
            {
                if (s_TurnedOff || string.IsNullOrEmpty(p_Message))
                    return;

                /// The setup notice already covers these
                if (p_Message.Contains(BS_NO_CHANNEL_TEXT))
                    return;
                if (p_Message.Contains(BS_INVALID_TOKEN_TEXT) && string.IsNullOrEmpty(s_Twitch?.OAuthToken))
                    return;

                if (!s_Shown.Add(p_Message))
                    return;
            }

            Say(p_Message);
        }

        /// <summary>
        /// The Twitch channels live in BeatSaberPlus' TwitchSettings.json. If it can't be read, assume a channel is
        /// set rather than nag about it.
        /// </summary>
        private static bool HasChannel()
        {
            try
            {
                if (!File.Exists(SettingsFilePath))
                    return false;

                var l_Channels = JObject.Parse(File.ReadAllText(SettingsFilePath, Encoding.UTF8))["Channels"] as JArray;
                return l_Channels != null && l_Channels.Any(x => !string.IsNullOrWhiteSpace(x?.Value<string>("Name")));
            }
            catch (Exception l_Exception)
            {
                Log.Warning("Couldn't read " + SettingsFilePath + ": " + l_Exception.Message);
                return true;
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
