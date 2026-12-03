using CP_SDK.Chat;
using CP_SDK.Chat.Interfaces;
using CP_SDK.Chat.Services;
using FluxerSongRequests.Gateway;
using FluxerSongRequests.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;

namespace FluxerSongRequests
{
    /// <summary>
    /// Fluxer chat service for ChatPlexSDK / BeatSaberPlus. Registered with CP_SDK.Chat.Service.RegisterExternalService,
    /// so every BeatSaberPlus chat feature (ChatRequest's !bsr, the in-game chat, ...) sees Fluxer messages
    /// like Twitch ones, and replies go back to the Fluxer channel the request came from.
    /// </summary>
    public class FluxerService : ChatServiceBase, IChatService
    {
        /// <summary>Permission bits that make someone a moderator for BeatSaberPlus (ADMINISTRATOR, MANAGE_GUILD, MANAGE_MESSAGES)</summary>
        private const ulong MODERATOR_PERMISSIONS = (1UL << 3) | (1UL << 5) | (1UL << 13);
        /// <summary>Text, voice, announcement and stage channels carry messages</summary>
        private static readonly HashSet<int> s_MessageChannelTypes = new HashSet<int> { 0, 2, 5, 13 };
        /// <summary>A safe upper bound for every account (bots get 4000)</summary>
        private const int MAX_MESSAGE_LENGTH = 2000;
        private const string DEFAULT_NAME_COLOR = "#8C8CFF";

        private static readonly Regex s_CustomEmojiRegex    = new Regex(@"<a?:([A-Za-z0-9_~\-]+):\d+>", RegexOptions.Compiled);
        private static readonly Regex s_UserMentionRegex    = new Regex(@"<@!?(\d+)>", RegexOptions.Compiled);
        private static readonly Regex s_RoleMentionRegex    = new Regex(@"<@&(\d+)>", RegexOptions.Compiled);
        private static readonly Regex s_ChannelMentionRegex = new Regex(@"<#(\d+)>", RegexOptions.Compiled);

        private class RoleInfo
        {
            internal string Id;
            internal string Name;
            internal int    Color;
            internal int    Position;
            internal ulong  Permissions;
        }
        private class ChannelInfo
        {
            internal string Id;
            internal string Name;
            internal int    Type;
        }
        private class GuildInfo
        {
            internal string Id;
            internal string Name;
            internal string OwnerId;
            internal ConcurrentDictionary<string, RoleInfo>     Roles       = new ConcurrentDictionary<string, RoleInfo>();
            internal ConcurrentDictionary<string, ChannelInfo>  Channels    = new ConcurrentDictionary<string, ChannelInfo>();
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        public string DisplayName { get; } = "Fluxer";
        public Color  AccentColor { get; } = new Color(0.30f, 0.33f, 0.95f, 0.75f);

        public ReadOnlyCollection<(IChatService, IChatChannel)> Channels
            => m_Channels.Values.Select(x => ((IChatService)this, (IChatChannel)x)).ToList().AsReadOnly();

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private readonly object                                     m_Lock          = new object();
        private readonly FluxerGateway                              m_Gateway       = new FluxerGateway();
        private readonly ConcurrentDictionary<string, GuildInfo>    m_Guilds        = new ConcurrentDictionary<string, GuildInfo>();
        private readonly ConcurrentDictionary<string, FluxerChannel> m_Channels     = new ConcurrentDictionary<string, FluxerChannel>();
        private readonly ConcurrentDictionary<string, bool>         m_WarnedChannels = new ConcurrentDictionary<string, bool>();

        private readonly object                                     m_NoticeLock    = new object();
        private readonly ConcurrentDictionary<string, bool>         m_PendingGuilds = new ConcurrentDictionary<string, bool>();

        private FluxerRest  m_Rest;
        private bool        m_Started;
        private string      m_SelfId;
        private string      m_SelfName;
        /// <summary>BeatSaberPlus says "Success connecting" once per connection, not after every silent reconnect</summary>
        private bool        m_LoginAnnounced;
        /// <summary>All servers from READY have arrived, so missing channels can be told apart from loading ones</summary>
        private volatile bool m_GuildsLoaded;
        /// <summary>The setup problem last shown in chat, so each one is said once</summary>
        private string      m_Notice;

        /// <summary>For the test harness</summary>
        internal FluxerGateway Gateway => m_Gateway;

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        public FluxerService()
        {
            m_Gateway.OnDispatch    += Gateway_OnDispatch;
            m_Gateway.OnFatal       += Notice;
            m_Gateway.OnProblem     += Notice;
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        public void Start()
        {
            /// BeatSaberPlus starts its own Twitch service right before this one
            try { TwitchControl.OnServicesStarted(); }
            catch (Exception l_Exception) { Log.Error("Failed to set up the Twitch switch"); Log.Error(l_Exception); }

            lock (m_Lock)
            {
                if (m_Started)
                    return;

                m_Started = true;
                Connect();
            }
        }

        public void Stop()
        {
            lock (m_Lock)
            {
                if (!m_Started)
                    return;

                m_Started = false;
                Disconnect();
            }
        }

        private void Connect()
        {
            ClearNotice();

            var l_Config = FluxerConfig.Instance;
            if (!l_Config.FluxerEnabled)
            {
                Log.Info("Fluxer is off");
                return;
            }

            if (string.IsNullOrEmpty(l_Config.BotToken))
            {
                Log.Info("No bot token set");
                Notice("No bot token set: paste it in the Fluxer Settings card");
                return;
            }

            m_Rest = new FluxerRest(l_Config.NormalizedApiBaseUrl, l_Config.BotToken);
            m_Rest.OnSendFailed += Rest_OnSendFailed;

            var l_Rest = m_Rest;
            m_Gateway.Start(l_Config.BotToken, (p_Token) => l_Rest.GetGatewayUrl(p_Token));
        }

        private void Disconnect()
        {
            m_Gateway.Stop();

            m_Rest?.Dispose();
            m_Rest = null;

            foreach (var l_Channel in m_Channels.Values)
                m_OnLeaveRoomCallbacks.InvokeAll(this, l_Channel);

            m_Channels.Clear();
            m_Guilds.Clear();
            m_PendingGuilds.Clear();
            m_WarnedChannels.Clear();
            m_SelfId            = null;
            m_SelfName          = null;
            m_LoginAnnounced    = false;
            m_GuildsLoaded      = false;
        }

        /// <summary>
        /// Apply new settings: reconnect if Fluxer was switched or the credentials changed, otherwise only
        /// re-evaluate the watched channels
        /// </summary>
        internal void OnSettingsChanged(bool p_Reconnect)
        {
            lock (m_Lock)
            {
                if (!m_Started)
                    return;

                if (p_Reconnect)
                {
                    Disconnect();
                    Connect();
                }
                else
                    RefreshWatchedChannels();
            }
        }

        public void RecacheEmotes()
        {
            /// Fluxer custom emojis are shown as :name:, nothing to cache
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        public string WebPageHTMLForm()                                     => Web.FluxerWebPage.HTMLForm(FluxerConfig.Instance);
        public string WebPageHTML()                                         => string.Empty;
        public string WebPageJS()                                           => Web.FluxerWebPage.JS;
        public string WebPageJSValidate()                                   => string.Empty;
        public void   WebPageOnPost(Dictionary<string, string> p_PostData)  => Web.FluxerWebPage.OnPost(this, FluxerConfig.Instance, p_PostData);

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        public void SendTextMessage(IChatChannel p_Channel, string p_Message)
        {
            if (!(p_Channel is FluxerChannel l_Channel) || string.IsNullOrWhiteSpace(p_Message))
                return;

            var l_Config = FluxerConfig.Instance;
            if (!l_Config.CanSendMessages || !l_Channel.CanSendMessages)
                return;

            var l_Content = p_Message;
            if (l_Config.StripReplyPrefix && l_Content.StartsWith("!"))
                l_Content = l_Content.Substring(1).TrimStart();

            if (l_Content.Length == 0)
                return;

            if (l_Content.Length > MAX_MESSAGE_LENGTH)
                l_Content = l_Content.Substring(0, MAX_MESSAGE_LENGTH - 1) + "…";

            m_Rest?.QueueMessage(l_Channel.Id, l_Content);
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>No stream to be live on: Fluxer is chat only</summary>
        public bool IsConnectedAndLive() => false;

        public string PrimaryChannelName()
            => m_Channels.Values.Select(x => x.Name).FirstOrDefault() ?? string.Empty;

        /// <summary>Temp channels are a Twitch feature (watching other streamers' chats)</summary>
        public void JoinTempChannel(string p_GroupIdentifier, string p_ChannelName, string p_Prefix, bool p_CanSendMessage) { }
        public void LeaveTempChannel(string p_ChannelName) { }
        public bool IsInTempChannel(string p_ChannelName) => false;
        public void LeaveAllTempChannel(string p_GroupIdentifier) { }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private void Gateway_OnDispatch(string p_Event, JToken p_Data)
        {
            if (p_Data == null || p_Data.Type == JTokenType.Null)
                return;

            switch (p_Event)
            {
                case "READY":                   OnReady(p_Data);                                        break;
                case "GUILD_CREATE":
                case "GUILD_SYNC":              OnGuildCreate(p_Data);                                  break;
                case "GUILD_UPDATE":            OnGuildUpdate(p_Data);                                  break;
                case "GUILD_DELETE":            OnGuildDelete(p_Data);                                  break;
                case "GUILD_ROLE_CREATE":
                case "GUILD_ROLE_UPDATE":       UpsertRole(p_Data.Value<string>("guild_id"), p_Data["role"]); break;
                case "GUILD_ROLE_UPDATE_BULK":  OnRolesBulk(p_Data);                                    break;
                case "GUILD_ROLE_DELETE":       OnRoleDelete(p_Data);                                   break;
                case "CHANNEL_CREATE":
                case "CHANNEL_UPDATE":          UpsertChannel(p_Data.Value<string>("guild_id"), p_Data); RefreshWatchedChannels(); break;
                case "CHANNEL_UPDATE_BULK":     OnChannelsBulk(p_Data);                                 break;
                case "CHANNEL_DELETE":          OnChannelDelete(p_Data);                                break;
                case "MESSAGE_CREATE":          OnMessageCreate(p_Data);                                break;
            }
        }

        private void OnReady(JToken p_Data)
        {
            var l_User = p_Data["user"];
            m_SelfId    = l_User?.Value<string>("id");
            m_SelfName  = l_User?.Value<string>("global_name") ?? l_User?.Value<string>("username") ?? "bot";
            Log.Info($"Logged in to Fluxer as {m_SelfName} ({m_SelfId})");

            /// Servers in READY arrive one by one as GUILD_CREATE
            m_PendingGuilds.Clear();
            if (p_Data["guilds"] is JArray l_Guilds)
            {
                foreach (var l_Guild in l_Guilds)
                {
                    var l_Id = l_Guild.Value<string>("id");
                    if (l_Id != null && !m_Guilds.ContainsKey(l_Id))
                        m_PendingGuilds[l_Id] = true;
                }
            }
            m_GuildsLoaded = m_PendingGuilds.IsEmpty;

            if (!m_LoginAnnounced)
            {
                m_LoginAnnounced = true;
                m_OnLoginCallbacks.InvokeAll(this);
            }

            CheckSetup();
        }

        private void OnGuildCreate(JToken p_Data)
        {
            var l_Id = p_Data.Value<string>("id");
            if (l_Id == null || p_Data.Value<bool?>("unavailable") == true)
                return;

            var l_Properties = p_Data["properties"] as JObject;
            var l_Guild = new GuildInfo
            {
                Id      = l_Id,
                Name    = l_Properties?.Value<string>("name") ?? p_Data.Value<string>("name") ?? "Fluxer",
                OwnerId = l_Properties?.Value<string>("owner_id") ?? p_Data.Value<string>("owner_id")
            };

            if (p_Data["roles"] is JArray l_Roles)
            {
                foreach (var l_Role in l_Roles)
                    AddRole(l_Guild, l_Role);
            }

            if (p_Data["channels"] is JArray l_GuildChannels)
            {
                foreach (var l_Channel in l_GuildChannels)
                    AddChannel(l_Guild, l_Channel);
            }

            m_Guilds[l_Id] = l_Guild;
            Log.Info($"Joined server \"{l_Guild.Name}\" ({l_Guild.Channels.Count} visible channels)");

            if (m_PendingGuilds.TryRemove(l_Id, out _) && m_PendingGuilds.IsEmpty)
                m_GuildsLoaded = true;

            RefreshWatchedChannels();
        }

        private void OnGuildUpdate(JToken p_Data)
        {
            var l_Id = p_Data.Value<string>("guild_id") ?? p_Data.Value<string>("id");
            if (l_Id == null || !m_Guilds.TryGetValue(l_Id, out var l_Guild))
                return;

            l_Guild.Name    = p_Data.Value<string>("name")      ?? l_Guild.Name;
            l_Guild.OwnerId = p_Data.Value<string>("owner_id")  ?? l_Guild.OwnerId;
        }

        private void OnGuildDelete(JToken p_Data)
        {
            /// unavailable = a short outage on Fluxer's side: keep everything, the server comes back with GUILD_CREATE
            var l_Id = p_Data.Value<string>("id") ?? p_Data.Value<string>("guild_id");
            if (l_Id == null || p_Data.Value<bool?>("unavailable") == true || !m_Guilds.TryRemove(l_Id, out _))
                return;

            foreach (var l_Channel in m_Channels.Values.Where(x => x.GuildId == l_Id).ToList())
            {
                if (m_Channels.TryRemove(l_Channel.Id, out _))
                    m_OnLeaveRoomCallbacks.InvokeAll(this, l_Channel);
            }

            CheckSetup();
        }

        private void UpsertRole(string p_GuildId, JToken p_Role)
        {
            if (p_GuildId != null && p_Role != null && m_Guilds.TryGetValue(p_GuildId, out var l_Guild))
                AddRole(l_Guild, p_Role);
        }

        private void OnRolesBulk(JToken p_Data)
        {
            var l_GuildId = p_Data.Value<string>("guild_id");
            if (p_Data["roles"] is JArray l_Roles)
            {
                foreach (var l_Role in l_Roles)
                    UpsertRole(l_GuildId, l_Role);
            }
        }

        private void OnRoleDelete(JToken p_Data)
        {
            var l_GuildId   = p_Data.Value<string>("guild_id");
            var l_RoleId    = p_Data.Value<string>("role_id");
            if (l_GuildId != null && l_RoleId != null && m_Guilds.TryGetValue(l_GuildId, out var l_Guild))
                l_Guild.Roles.TryRemove(l_RoleId, out _);
        }

        private void UpsertChannel(string p_GuildId, JToken p_Channel)
        {
            if (p_GuildId != null && m_Guilds.TryGetValue(p_GuildId, out var l_Guild))
                AddChannel(l_Guild, p_Channel);
        }

        private void OnChannelsBulk(JToken p_Data)
        {
            var l_GuildId = p_Data.Value<string>("guild_id");
            if (p_Data["channels"] is JArray l_Channels)
            {
                foreach (var l_Channel in l_Channels)
                    UpsertChannel(l_GuildId, l_Channel);
            }

            RefreshWatchedChannels();
        }

        private void OnChannelDelete(JToken p_Data)
        {
            var l_Id        = p_Data.Value<string>("id");
            var l_GuildId   = p_Data.Value<string>("guild_id");
            if (l_Id == null)
                return;

            if (l_GuildId != null && m_Guilds.TryGetValue(l_GuildId, out var l_Guild))
                l_Guild.Channels.TryRemove(l_Id, out _);

            if (m_Channels.TryRemove(l_Id, out var l_Removed))
                m_OnLeaveRoomCallbacks.InvokeAll(this, l_Removed);

            CheckSetup();
        }

        private static void AddRole(GuildInfo p_Guild, JToken p_Role)
        {
            var l_Id = p_Role.Value<string>("id");
            if (l_Id == null)
                return;

            ulong.TryParse(p_Role.Value<string>("permissions") ?? "0", NumberStyles.Integer, CultureInfo.InvariantCulture, out var l_Permissions);

            p_Guild.Roles[l_Id] = new RoleInfo
            {
                Id          = l_Id,
                Name        = p_Role.Value<string>("name"),
                Color       = p_Role.Value<int?>("color") ?? 0,
                Position    = p_Role.Value<int?>("position") ?? 0,
                Permissions = l_Permissions
            };
        }

        private static void AddChannel(GuildInfo p_Guild, JToken p_Channel)
        {
            var l_Id = p_Channel.Value<string>("id");
            if (l_Id == null)
                return;

            p_Guild.Channels[l_Id] = new ChannelInfo
            {
                Id      = l_Id,
                Name    = p_Channel.Value<string>("name") ?? l_Id,
                Type    = p_Channel.Value<int?>("type") ?? -1
            };
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>
        /// With channels configured, every matching channel is joined up front (so queue open/close announcements reach it).
        /// With none configured, any text channel is accepted and joined on its first message.
        /// </summary>
        private void RefreshWatchedChannels()
        {
            var l_Filters = FluxerConfig.Instance.Channels;

            foreach (var l_Guild in m_Guilds.Values)
            {
                foreach (var l_Info in l_Guild.Channels.Values)
                {
                    if (l_Filters.Count > 0 && s_MessageChannelTypes.Contains(l_Info.Type) && MatchesFilter(l_Info, l_Filters))
                        GetOrJoinChannel(l_Guild, l_Info);
                }
            }

            /// Leave channels that no longer match (settings changed, channel renamed or hidden)
            foreach (var l_Channel in m_Channels.Values.ToList())
            {
                if (!IsWatched(l_Channel.GuildId, l_Channel.Id))
                {
                    if (m_Channels.TryRemove(l_Channel.Id, out _))
                        m_OnLeaveRoomCallbacks.InvokeAll(this, l_Channel);
                }
                else
                {
                    l_Channel.CanSendMessages = FluxerConfig.Instance.CanSendMessages;
                    if (m_Guilds.TryGetValue(l_Channel.GuildId, out var l_Guild) && l_Guild.Channels.TryGetValue(l_Channel.Id, out var l_Info))
                        l_Channel.Name = "#" + l_Info.Name;
                }
            }

            CheckSetup();
        }

        /// <summary>
        /// Once every server has loaded: say if the bot is in no server, or none of the request channels exist
        /// </summary>
        private void CheckSetup()
        {
            if (!m_GuildsLoaded)
                return;

            var l_Filters = FluxerConfig.Instance.Channels;
            if (m_Guilds.IsEmpty)
                Notice("Not in a server yet: press \"Add the bot to your server\" in the Fluxer Settings card");
            else if (l_Filters.Count > 0 && m_Channels.IsEmpty)
                Notice($"Request channel{(l_Filters.Count > 1 ? "s" : "")} not found: {string.Join(", ", l_Filters)}. Check the names in the Fluxer Settings card");
            else
                ClearNotice();
        }

        private bool IsWatched(string p_GuildId, string p_ChannelId)
        {
            if (p_GuildId == null || !m_Guilds.TryGetValue(p_GuildId, out var l_Guild) || !l_Guild.Channels.TryGetValue(p_ChannelId, out var l_Info))
                return false;

            if (!s_MessageChannelTypes.Contains(l_Info.Type))
                return false;

            var l_Filters = FluxerConfig.Instance.Channels;
            return l_Filters.Count == 0 || MatchesFilter(l_Info, l_Filters);
        }

        private static bool MatchesFilter(ChannelInfo p_Channel, List<string> p_Filters)
        {
            foreach (var l_Filter in p_Filters)
            {
                var l_Value = l_Filter.Trim().TrimStart('#');
                if (l_Value.Length == 0)
                    continue;

                if (l_Value == p_Channel.Id || string.Equals(l_Value, p_Channel.Name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private FluxerChannel GetOrJoinChannel(GuildInfo p_Guild, ChannelInfo p_Info)
        {
            if (m_Channels.TryGetValue(p_Info.Id, out var l_Existing))
                return l_Existing;

            var l_Channel = new FluxerChannel
            {
                Id              = p_Info.Id,
                Name            = "#" + p_Info.Name,
                GuildId         = p_Guild.Id,
                GuildName       = p_Guild.Name,
                CanSendMessages = FluxerConfig.Instance.CanSendMessages
            };

            if (!m_Channels.TryAdd(p_Info.Id, l_Channel))
                return m_Channels[p_Info.Id];

            Log.Info($"Listening for requests in {l_Channel.Name} on \"{p_Guild.Name}\"");
            m_OnJoinRoomCallbacks.InvokeAll(this, l_Channel);
            return l_Channel;
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private void OnMessageCreate(JToken p_Data)
        {
            var l_Author = p_Data["author"];
            if (l_Author == null || p_Data["webhook_id"] != null)
                return;

            var l_AuthorId = l_Author.Value<string>("id");
            if (l_AuthorId == null || l_AuthorId == m_SelfId || l_Author.Value<bool?>("bot") == true || l_Author.Value<bool?>("system") == true)
                return;

            /// Direct messages are ignored: requests come from server channels
            var l_GuildId   = p_Data.Value<string>("guild_id");
            var l_ChannelId = p_Data.Value<string>("channel_id");
            if (l_GuildId == null || l_ChannelId == null || !IsWatched(l_GuildId, l_ChannelId))
                return;

            var l_Content = p_Data.Value<string>("content");
            if (string.IsNullOrWhiteSpace(l_Content))
                return;

            var l_Guild     = m_Guilds[l_GuildId];
            var l_Channel   = GetOrJoinChannel(l_Guild, l_Guild.Channels[l_ChannelId]);
            var l_Member    = p_Data["member"] as JObject;
            var l_Mentions  = p_Data["mentions"] as JArray;

            var l_Message = new FluxerMessage
            {
                Id      = p_Data.Value<string>("id"),
                Message = CleanContent(l_Content, l_Guild, l_Mentions),
                Sender  = BuildUser(l_Guild, l_Author, l_Member),
                Channel = l_Channel,
                IsPing  = m_SelfId != null && l_Mentions != null && l_Mentions.Any(x => x.Value<string>("id") == m_SelfId)
            };

            m_OnTextMessageReceivedCallbacks.InvokeAll(this, l_Message);
        }

        private FluxerUser BuildUser(GuildInfo p_Guild, JToken p_Author, JObject p_Member)
        {
            var l_Id            = p_Author.Value<string>("id");
            var l_UserName      = p_Author.Value<string>("username") ?? l_Id;
            var l_DisplayName   = p_Member?.Value<string>("nick");
            if (string.IsNullOrWhiteSpace(l_DisplayName))
                l_DisplayName = p_Author.Value<string>("global_name");
            if (string.IsNullOrWhiteSpace(l_DisplayName))
                l_DisplayName = l_UserName;

            /// @everyone has the guild's ID
            ulong l_Permissions = 0;
            if (p_Guild.Roles.TryGetValue(p_Guild.Id, out var l_Everyone))
                l_Permissions |= l_Everyone.Permissions;

            RoleInfo l_ColorRole = null;
            if (p_Member?["roles"] is JArray l_RoleIds)
            {
                foreach (var l_RoleId in l_RoleIds.Values<string>())
                {
                    if (l_RoleId == null || !p_Guild.Roles.TryGetValue(l_RoleId, out var l_Role))
                        continue;

                    l_Permissions |= l_Role.Permissions;

                    if (l_Role.Color != 0 && (l_ColorRole == null || l_Role.Position > l_ColorRole.Position))
                        l_ColorRole = l_Role;
                }
            }

            var l_IsBroadcaster = l_Id == p_Guild.OwnerId || FluxerConfig.Instance.BroadcasterUserIds.Contains(l_Id);

            return new FluxerUser
            {
                Id              = l_Id,
                UserName        = l_UserName,
                DisplayName     = l_DisplayName,
                PaintedName     = EscapeRichText(l_DisplayName),
                Color           = l_ColorRole != null ? "#" + l_ColorRole.Color.ToString("X6") : DEFAULT_NAME_COLOR,
                IsBroadcaster   = l_IsBroadcaster,
                IsModerator     = l_IsBroadcaster || (l_Permissions & MODERATOR_PERMISSIONS) != 0
            };
        }

        /// <summary>
        /// Turn Fluxer markup into readable text: &lt;:emoji:123&gt; → :emoji:, &lt;@123&gt; → @name, &lt;#123&gt; → #channel
        /// </summary>
        private static string CleanContent(string p_Content, GuildInfo p_Guild, JArray p_Mentions)
        {
            var l_Content = s_CustomEmojiRegex.Replace(p_Content, ":$1:");

            l_Content = s_UserMentionRegex.Replace(l_Content, (p_Match) =>
            {
                var l_User = p_Mentions?.FirstOrDefault(x => x.Value<string>("id") == p_Match.Groups[1].Value);
                var l_Name = l_User?.Value<string>("global_name") ?? l_User?.Value<string>("username");
                return l_Name != null ? "@" + l_Name : p_Match.Value;
            });
            l_Content = s_RoleMentionRegex.Replace(l_Content, (p_Match) =>
                p_Guild.Roles.TryGetValue(p_Match.Groups[1].Value, out var l_Role) ? "@" + l_Role.Name : p_Match.Value);
            l_Content = s_ChannelMentionRegex.Replace(l_Content, (p_Match) =>
                p_Guild.Channels.TryGetValue(p_Match.Groups[1].Value, out var l_Channel) ? "#" + l_Channel.Name : p_Match.Value);

            return l_Content.Replace("\r", "").Replace('\n', ' ').Trim();
        }

        /// <summary>
        /// Display names go into TextMeshPro rich text as-is, stop tags in them
        /// </summary>
        private static string EscapeRichText(string p_Text)
        {
            var l_Builder = new StringBuilder(p_Text.Length + 8);
            foreach (var l_Char in p_Text)
            {
                if (l_Char == '<')      l_Builder.Append("<​");
                else if (l_Char == '>') l_Builder.Append("​>");
                else                    l_Builder.Append(l_Char);
            }
            return l_Builder.ToString();
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private void Rest_OnSendFailed(string p_ChannelId, HttpStatusCode p_Status)
        {
            if (p_Status != HttpStatusCode.Forbidden && p_Status != HttpStatusCode.NotFound)
                return;

            /// Say it once per channel, not on every reply
            if (!m_WarnedChannels.TryAdd(p_ChannelId, true))
                return;

            var l_Name = m_Channels.TryGetValue(p_ChannelId, out var l_Channel) ? l_Channel.Name : p_ChannelId;
            SystemMessage($"Can't post in {l_Name}: give the bot the Send Messages permission there");
        }

        /// <summary>
        /// Tell the streamer about a setup problem, once: the same text isn't repeated until the problem went away
        /// </summary>
        private void Notice(string p_Message)
        {
            lock (m_NoticeLock)
            {
                if (p_Message == m_Notice)
                    return;

                m_Notice = p_Message;
            }

            SystemMessage(p_Message);
        }

        private void ClearNotice()
        {
            lock (m_NoticeLock)
                m_Notice = null;
        }

        /// <summary>
        /// A line in the in-game chat, shown by BeatSaberPlus as "[Fluxer] ..."
        /// </summary>
        private void SystemMessage(string p_Message)
        {
            try
            {
                m_OnSystemMessageCallbacks.InvokeAll(this, p_Message);
            }
            catch (Exception l_Exception)
            {
                Log.Error(l_Exception);
            }
        }
    }
}
