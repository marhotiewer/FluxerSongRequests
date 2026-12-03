using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FluxerSongRequests
{
    /// <summary>
    /// Settings for the Fluxer chat service. Stored next to BeatSaberPlus' own chat settings in
    /// %LocalAppData%\.ChatPlex\FluxerSongRequests.json and edited from the BeatSaberPlus chat settings web page.
    /// </summary>
    internal class FluxerConfig
    {
        /// <summary>Default public API of the official Fluxer instance</summary>
        internal const string DEFAULT_API_BASE_URL = "https://api.fluxer.app";

        /// <summary>Connect to Fluxer. Off (default until turned on in the settings page): nothing connects and nothing shows in the in-game chat.</summary>
        [JsonProperty] public bool          FluxerEnabled       = false;
        /// <summary>BeatSaberPlus' built-in Twitch chat. Off (default): Twitch never connects or posts (no token warnings).</summary>
        [JsonProperty] public bool          TwitchEnabled       = false;
        /// <summary>The bot's token from Fluxer: "application id.secret"</summary>
        [JsonProperty] public string        BotToken            = "";
        /// <summary>Channel IDs or names (with or without #) to read requests from. Empty = every text channel the bot can see.</summary>
        [JsonProperty] public List<string>  Channels            = new List<string>();
        /// <summary>Let the bot post replies (request confirmations, errors, queue status...)</summary>
        [JsonProperty] public bool          CanSendMessages     = true;
        /// <summary>BeatSaberPlus starts its replies with "! " (a Twitch convention). Remove it on Fluxer.</summary>
        [JsonProperty] public bool          StripReplyPrefix    = true;
        /// <summary>Extra user IDs treated as the streamer (the server owner always is)</summary>
        [JsonProperty] public List<string>  BroadcasterUserIds  = new List<string>();
        /// <summary>API base URL, only change this for a self-hosted Fluxer instance</summary>
        [JsonProperty] public string        ApiBaseUrl          = DEFAULT_API_BASE_URL;

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>Overridable for tests</summary>
        internal static string FilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ".ChatPlex", "FluxerSongRequests.json");

        private static readonly object  s_Lock      = new object();
        private static FluxerConfig     s_Instance  = null;

        internal static FluxerConfig Instance
        {
            get
            {
                lock (s_Lock)
                {
                    if (s_Instance == null)
                        s_Instance = Load();

                    return s_Instance;
                }
            }
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        internal string NormalizedApiBaseUrl
        {
            get
            {
                var l_Url = string.IsNullOrWhiteSpace(ApiBaseUrl) ? DEFAULT_API_BASE_URL : ApiBaseUrl.Trim();
                l_Url = l_Url.TrimEnd('/');
                if (l_Url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                    l_Url = l_Url.Substring(0, l_Url.Length - 3);

                return l_Url;
            }
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        internal static void ResetForTests()
        {
            lock (s_Lock)
                s_Instance = null;
        }

        private static FluxerConfig Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var l_Config = JsonConvert.DeserializeObject<FluxerConfig>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new FluxerConfig();
                    l_Config.Sanitize();
                    l_Config.SaveInternal();
                    return l_Config;
                }
            }
            catch (Exception l_Exception)
            {
                Log.Error("Failed to read " + FilePath + ", using defaults");
                Log.Error(l_Exception);

                try { File.Move(FilePath, FilePath + ".broken_" + DateTime.UtcNow.Ticks); }
                catch { }
            }

            var l_New = new FluxerConfig();
            l_New.SaveInternal();
            return l_New;
        }

        internal void Save()
        {
            lock (s_Lock)
                SaveInternal();
        }

        private void SaveInternal()
        {
            try
            {
                Sanitize();
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(this, Formatting.Indented), Encoding.UTF8);
            }
            catch (Exception l_Exception)
            {
                Log.Error("Failed to write " + FilePath);
                Log.Error(l_Exception);
            }
        }

        private void Sanitize()
        {
            BotToken            = (BotToken ?? "").Trim();
            Channels            = Channels ?? new List<string>();
            BroadcasterUserIds  = BroadcasterUserIds ?? new List<string>();
            ApiBaseUrl          = string.IsNullOrWhiteSpace(ApiBaseUrl) ? DEFAULT_API_BASE_URL : ApiBaseUrl.Trim();

            Channels.RemoveAll(x => string.IsNullOrWhiteSpace(x));
            BroadcasterUserIds.RemoveAll(x => string.IsNullOrWhiteSpace(x));
        }
    }
}
