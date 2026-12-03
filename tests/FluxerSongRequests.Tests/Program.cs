using CP_SDK.Chat.Interfaces;
using FluxerSongRequests.Models;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace FluxerSongRequests.Tests
{
    internal static class Program
    {
        private const string TOKEN      = "1189375284394692608.s3cr3t-token";
        private const string TOKEN_2    = "1189375284394692608.n3w-token";
        private const string GUILD      = "700";
        private const string OWNER      = "100";
        private const string BOT_ID     = "900";
        private const string CH_GENERAL = "10";
        private const string CH_REQUEST = "11";
        private const string ROLE_MOD   = "50";
        private const string ROLE_COLOR = "51";

        private static int s_Failures = 0;
        private static int s_Checks   = 0;

        private static readonly ConcurrentQueue<IChatMessage>   s_Messages      = new ConcurrentQueue<IChatMessage>();
        private static readonly ConcurrentQueue<string>         s_System        = new ConcurrentQueue<string>();
        private static readonly ConcurrentQueue<string>         s_Joined        = new ConcurrentQueue<string>();
        private static readonly ConcurrentQueue<string>         s_Left          = new ConcurrentQueue<string>();
        private static int s_Logins;

        private static async Task<int> Main()
        {
            Log.InfoSink    = x => Console.WriteLine("    [info] " + x);
            Log.WarningSink = x => Console.WriteLine("    [warn] " + x);
            Log.ErrorSink   = x => Console.WriteLine("    [error] " + x);

            await using var l_Server = new FakeFluxer();
            await l_Server.StartAsync();
            Console.WriteLine("Fake Fluxer at " + l_Server.BaseUrl);

            var l_Dir = Path.Combine(Path.GetTempPath(), "fluxersongrequests-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(l_Dir);
            FluxerConfig.FilePath = Path.Combine(l_Dir, "FluxerSongRequests.json");
            var l_Defaults = new FluxerConfig();
            Check(!l_Defaults.FluxerEnabled && !l_Defaults.TwitchEnabled, "Fluxer and Twitch are both off by default");

            File.WriteAllText(FluxerConfig.FilePath, new JObject
            {
                ["FluxerEnabled"] = true,
                ["TwitchEnabled"] = true,
                ["BotToken"]    = TOKEN,
                ["ApiBaseUrl"]  = l_Server.BaseUrl + "/v1/",
                ["Channels"]    = new JArray("#Song-Requests")
            }.ToString());
            FluxerConfig.ResetForTests();

            try
            {
                await Run(l_Server);
            }
            catch (Exception l_Exception)
            {
                Fail("Unexpected exception: " + l_Exception);
            }

            Console.WriteLine();
            Console.WriteLine(s_Failures == 0 ? $"ALL {s_Checks} CHECKS PASSED" : $"{s_Failures} OF {s_Checks} CHECKS FAILED");
            return s_Failures == 0 ? 0 : 1;
        }

        private static async Task Run(FakeFluxer p_Server)
        {
            /// --- Registration, as Plugin does it ---
            var l_Service = new FluxerService();
            CP_SDK.Chat.Service.RegisterExternalService(l_Service);
            Check(CP_SDK.Chat.Service.RegisteredForTests.Contains(l_Service), "service is registered with ChatPlexSDK");
            Check(l_Service.DisplayName == "Fluxer", "display name is Fluxer");

            l_Service.OnTextMessageReceived += (s, m) => s_Messages.Enqueue(m);
            l_Service.OnSystemMessage       += (s, m) => s_System.Enqueue(m);
            l_Service.OnJoinChannel         += (s, c) => s_Joined.Enqueue(c.Name);
            l_Service.OnLeaveChannel        += (s, c) => s_Left.Enqueue(c.Name);
            l_Service.OnLogin               += (s) => Interlocked.Increment(ref s_Logins);
            l_Service.Gateway.InvalidSessionDelayMinMs = 50;
            l_Service.Gateway.InvalidSessionDelayMaxMs = 100;
            l_Service.Gateway.InitialReconnectDelayMs  = 100;

            Section("Connect and identify");
            l_Service.Start();
            var l_Conn = await NextConnection(p_Server);
            Check(p_Server.LastGatewayBotAuthorization == "Bot " + TOKEN, "GET /v1/gateway/bot uses 'Bot <token>' (api URL with /v1/ suffix normalized)");
            Check(p_Server.LastGatewayQuery == "?v=1&encoding=json", $"gateway query is ?v=1&encoding=json (got {p_Server.LastGatewayQuery})");

            await l_Conn.SendAsync(Hello(400));
            var l_Identify = await l_Conn.NextAsync();
            Check(l_Identify.Value<int>("op") == 2, "client sends Identify after Hello");
            Check(l_Identify["d"].Value<string>("token") == TOKEN, "Identify carries the raw token, no prefix");
            Check(l_Identify["d"]["properties"]?.Value<string>("os") != null && l_Identify["d"]["properties"]?.Value<string>("browser") != null, "Identify has properties");

            await l_Conn.DispatchAsync("READY", 1, new JObject
            {
                ["session_id"]  = "sess-1",
                ["user"]        = new JObject { ["id"] = BOT_ID, ["username"] = "requestbot", ["bot"] = true },
                ["guilds"]      = new JArray(new JObject { ["id"] = GUILD, ["unavailable"] = true })
            });
            await l_Conn.DispatchAsync("GUILD_CREATE", 2, GuildCreate());
            await WaitUntil(() => s_Joined.Count >= 1);
            Check(s_Logins == 1, "OnLogin fired once (BeatSaberPlus shows it as \"Success connecting to Fluxer\")");
            Check(s_System.IsEmpty, "no extra connect message of our own");
            Check(s_Joined.SequenceEqual(new[] { "#song-requests" }), $"joins only the configured channel, matched by name case-insensitively (joined: {string.Join(",", s_Joined)})");
            Check(l_Service.Channels.Count == 1 && l_Service.Channels[0].Item1 == l_Service, "Channels lists (service, channel)");
            Check(l_Service.PrimaryChannelName() == "#song-requests", "PrimaryChannelName");

            Section("Heartbeats");
            await WaitUntil(() => l_Conn.HeartbeatCount >= 2, 3000);
            Check(l_Conn.HeartbeatCount >= 2, $"client heartbeats on the Hello interval ({l_Conn.HeartbeatCount} beats)");

            Section("Messages");
            int l_Seq = 3;
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, Message("m1", CH_GENERAL, "300", "bob", "!bsr 1a2b"));
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, Message("m2", CH_REQUEST, BOT_ID, "requestbot", "!bsr self", p_Bot: true));
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, Message("m3", CH_REQUEST, "301", "otherbot", "!bsr fromabot", p_Bot: true));
            var l_WebhookMessage = Message("m4", CH_REQUEST, "302", "hook", "!bsr webhook");
            l_WebhookMessage["webhook_id"] = "4444";
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, l_WebhookMessage);
            var l_Dm = Message("m5", "99", "300", "bob", "!bsr dm");
            l_Dm.Remove("guild_id"); l_Dm.Remove("member");
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, l_Dm);

            var l_Request = Message("m6", CH_REQUEST, "200", "alex_vr", "!bsr 25f <:pog:777> <@900> in <#10> hi <@&50>", p_Nick: "Alex <b>VR</b>", p_Roles: new[] { ROLE_MOD, ROLE_COLOR });
            l_Request["mentions"] = new JArray(new JObject { ["id"] = BOT_ID, ["username"] = "requestbot", ["bot"] = true });
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, l_Request);
            await WaitUntil(() => s_Messages.Count >= 1);
            await Task.Delay(200);

            Check(s_Messages.Count == 1, $"only the request in the watched channel from a person gets through (got {s_Messages.Count}: {string.Join(" | ", s_Messages.Select(x => x.Message))})");
            var l_Msg = s_Messages.FirstOrDefault();
            if (l_Msg != null)
            {
                Check(l_Msg.Message == "!bsr 25f :pog: @requestbot in #general hi @Moderators", $"content cleaned (got '{l_Msg.Message}')");
                Check(l_Msg.Message.StartsWith("!bsr 25f"), "ChatRequest sees '!bsr 25f' at the start");
                Check(l_Msg.Id == "m6", "message ID kept");
                Check(l_Msg.IsPing, "mentioning the bot sets IsPing");
                Check(l_Msg.Channel is FluxerChannel c && c.Id == CH_REQUEST && !l_Msg.Channel.IsTemp, "channel is the Fluxer request channel");
                Check(l_Msg.Sender.Id == "200" && l_Msg.Sender.UserName == "alex_vr", "sender ID and username");
                Check(l_Msg.Sender.DisplayName == "Alex <b>VR</b>", "display name is the server nickname");
                Check(l_Msg.Sender.PaintedName == "Alex <​b​>VR<​/b​>", "painted name cannot inject rich text");
                Check(l_Msg.Sender.IsModerator && !l_Msg.Sender.IsBroadcaster, "MANAGE_MESSAGES role makes a moderator, not the streamer");
                Check(l_Msg.Sender.Color == "#3498DB", $"name color from the highest colored role (got {l_Msg.Sender.Color})");
                Check(l_Msg.Emotes != null && l_Msg.Sender.Badges != null, "emote and badge arrays are never null");
            }

            s_Messages.Clear();
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, Message("m7", CH_REQUEST, OWNER, "streamer", "!queue"));
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, Message("m8", CH_REQUEST, "303", "viewer", "!bsr abc"));
            await WaitUntil(() => s_Messages.Count >= 2);
            var l_Owner  = s_Messages.FirstOrDefault(x => x.Id == "m7");
            var l_Viewer = s_Messages.FirstOrDefault(x => x.Id == "m8");
            Check(l_Owner != null && l_Owner.Sender.IsBroadcaster && l_Owner.Sender.IsModerator, "server owner is the broadcaster");
            Check(l_Viewer != null && !l_Viewer.Sender.IsBroadcaster && !l_Viewer.Sender.IsModerator, "plain member is a viewer");
            Check(l_Viewer != null && l_Viewer.Sender.Color == "#8C8CFF" && l_Viewer.Sender.DisplayName == "viewer", "viewer gets default color, falls back to username");

            Section("Replies (HTTP), prefix stripping, mentions disabled, 429 retry");
            p_Server.NextPostResponses.Enqueue((429, "{\"code\":\"RATE_LIMITED\",\"message\":\"slow down\",\"retry_after\":0.3,\"global\":false}"));
            l_Service.SendTextMessage(l_Msg.Channel, "! @Alex (25f) Song added to the queue! @everyone");
            var l_Post1 = await NextPost(p_Server);
            var l_Post2 = await NextPost(p_Server);
            Check(l_Post1.ChannelId == CH_REQUEST && l_Post1.Authorization == "Bot " + TOKEN, "POST /v1/channels/{id}/messages with 'Bot <token>'");
            Check(l_Post2.Body.Value<string>("content") == "@Alex (25f) Song added to the queue! @everyone", $"'! ' prefix stripped (got '{l_Post2.Body.Value<string>("content")}')");
            Check(l_Post2.Body["allowed_mentions"]?["parse"] is JArray l_Parse && l_Parse.Count == 0, "allowed_mentions.parse is empty: replies never ping");
            Check((l_Post2.At - l_Post1.At).TotalSeconds >= 0.28, $"429 retried after retry_after ({(l_Post2.At - l_Post1.At).TotalSeconds:0.00}s)");

            l_Service.SendTextMessage(l_Msg.Channel, "first");
            l_Service.SendTextMessage(l_Msg.Channel, "second");
            l_Service.SendTextMessage(l_Msg.Channel, new string('x', 5000));
            var l_Ordered = new[] { await NextPost(p_Server), await NextPost(p_Server), await NextPost(p_Server) };
            Check(l_Ordered[0].Body.Value<string>("content") == "first" && l_Ordered[1].Body.Value<string>("content") == "second", "replies are sent in order");
            Check(l_Ordered[2].Body.Value<string>("content").Length == 2000, "long replies are cut to 2000 characters");

            p_Server.NextPostResponses.Enqueue((403, "{\"code\":\"MISSING_PERMISSIONS\",\"message\":\"Missing permissions\"}"));
            p_Server.NextPostResponses.Enqueue((403, "{\"code\":\"MISSING_PERMISSIONS\",\"message\":\"Missing permissions\"}"));
            l_Service.SendTextMessage(l_Msg.Channel, "denied 1");
            l_Service.SendTextMessage(l_Msg.Channel, "denied 2");
            await NextPost(p_Server); await NextPost(p_Server);
            await WaitUntil(() => s_System.Any(x => x.Contains("Send Messages")));
            Check(s_System.Count(x => x.Contains("Send Messages")) == 1, "a 403 tells the streamer once to grant Send Messages");

            Section("Settings page");
            var l_Html = l_Service.WebPageHTMLForm();
            Check(l_Html.Contains("name=\"fluxer_token\"") && l_Html.Contains(TOKEN) && l_Html.Contains("value=\"#Song-Requests\""), "form shows saved token and channels");
            Check(!l_Html.Contains("{FLUXER_"), "form has no unreplaced placeholders");
            Check(l_Service.WebPageJS().Contains("oauth2/authorize") && l_Service.WebPageJS().Contains("scope=bot"), "JS builds the bot invite link");
            Check(l_Service.WebPageJSValidate() == string.Empty, "no validation that would block saving");

            /// Unrelated post (our card was not on the page): nothing changes
            l_Service.WebPageOnPost(new Dictionary<string, string> { ["twitch_tokenchat"] = "oauth%3Aabc" });
            Check(FluxerConfig.Instance.Channels.SequenceEqual(new[] { "#Song-Requests" }), "posts without fluxer_ fields are ignored");

            /// Add #general, uncheck "strip prefix": no reconnect, #general is joined
            var l_ConnectionsBefore = p_Server.GatewayBotCalls;
            l_Service.WebPageOnPost(new Dictionary<string, string>
            {
                ["fluxer_enabled"]      = "on",
                ["fluxer_twitch"]       = "on",
                ["fluxer_token"]        = Uri.EscapeDataString(TOKEN),
                ["fluxer_channels"]     = "%23Song-Requests%2C+general",
                ["fluxer_cansend"]      = "on",
                ["fluxer_broadcasters"] = "",
                ["fluxer_apibase"]      = Uri.EscapeDataString(ApiUrl(p_Server)),
                ["twitch_channel1"]     = "someone"
            });
            await WaitUntil(() => s_Joined.Contains("#general"));
            Check(FluxerConfig.Instance.Channels.SequenceEqual(new[] { "#Song-Requests", "general" }), $"channel list parsed from the form (got {string.Join(",", FluxerConfig.Instance.Channels)})");
            Check(!FluxerConfig.Instance.StripReplyPrefix && FluxerConfig.Instance.CanSendMessages, "unchecked box saved as false, checked as true");
            Check(s_Joined.Contains("#general"), "newly listed channel joined without reconnecting");
            Check(p_Server.GatewayBotCalls == l_ConnectionsBefore && !l_Conn.Closed, "no reconnect when only channels changed");
            var l_Saved = JObject.Parse(File.ReadAllText(FluxerConfig.FilePath));
            Check(l_Saved["Channels"].Count() == 2, "settings written to disk");

            l_Service.SendTextMessage(l_Msg.Channel, "! kept prefix");
            Check((await NextPost(p_Server)).Body.Value<string>("content") == "! kept prefix", "prefix kept when the option is off");

            Section("Resume after a dropped connection");
            await l_Conn.CloseAsync(4000, "Session unavailable");
            l_Conn = await NextConnection(p_Server);
            await l_Conn.SendAsync(Hello(400));
            var l_Resume = await l_Conn.NextAsync();
            Check(l_Resume.Value<int>("op") == 6, $"client sends Resume (op {l_Resume.Value<int>("op")})");
            Check(l_Resume["d"]?.Value<string>("session_id") == "sess-1" && l_Resume["d"]?.Value<string>("token") == TOKEN, "Resume has session_id and token");
            Check(l_Resume["d"]?.Value<long>("seq") == l_Seq - 1, $"Resume has the last sequence ({l_Resume["d"]?.Value<long>("seq")} vs {l_Seq - 1})");
            await l_Conn.DispatchAsync("RESUMED", l_Seq - 1, new JObject());
            s_Messages.Clear();
            await l_Conn.DispatchAsync("MESSAGE_CREATE", l_Seq++, Message("m9", CH_REQUEST, "303", "viewer", "!bsr after-resume"));
            await WaitUntil(() => s_Messages.Count >= 1);
            Check(s_Messages.Any(x => x.Id == "m9"), "messages flow after resume, guild cache kept");

            Section("Op 7 Reconnect");
            await l_Conn.SendAsync(new JObject { ["op"] = 7 });
            await l_Conn.WaitClosedAsync();
            Check(l_Conn.ClientCloseStatus.HasValue && (int)l_Conn.ClientCloseStatus.Value != 1000 && (int)l_Conn.ClientCloseStatus.Value != 1001,
                  $"client closes with a resumable code ({(int?)l_Conn.ClientCloseStatus})");
            l_Conn = await NextConnection(p_Server);
            await l_Conn.SendAsync(Hello(400));
            l_Resume = await l_Conn.NextAsync();
            Check(l_Resume.Value<int>("op") == 6, "Reconnect leads to Resume");

            Section("Invalid session");
            await l_Conn.SendAsync(new JObject { ["op"] = 9, ["d"] = false });
            var l_Reidentify = await l_Conn.NextAsync();
            Check(l_Reidentify.Value<int>("op") == 2, "Invalid Session leads to a fresh Identify on the same socket");
            var l_SystemBeforeReady = s_System.Count;
            var l_JoinedBeforeReady = s_Joined.Count;
            await l_Conn.DispatchAsync("READY", 1, new JObject
            {
                ["session_id"]  = "sess-2",
                ["user"]        = new JObject { ["id"] = BOT_ID, ["username"] = "requestbot", ["bot"] = true },
                ["guilds"]      = new JArray()
            });
            await l_Conn.DispatchAsync("GUILD_CREATE", 2, GuildCreate());
            await Task.Delay(300);
            Check(s_Logins == 1, "a new session on the same connection isn't announced again");
            Check(s_System.Count == l_SystemBeforeReady && s_Joined.Count == l_JoinedBeforeReady, $"nor are its channels joined again (system: {string.Join(" | ", s_System)})");

            Section("Guild events");
            await l_Conn.DispatchAsync("CHANNEL_UPDATE", 3, new JObject { ["id"] = CH_GENERAL, ["guild_id"] = GUILD, ["type"] = 0, ["name"] = "chat" });
            await WaitUntil(() => s_Left.Contains("#general"));
            Check(s_Left.Contains("#general"), "renamed channel no longer matching is left");
            await l_Conn.DispatchAsync("GUILD_ROLE_UPDATE", 4, new JObject { ["guild_id"] = GUILD, ["role"] = Role(ROLE_MOD, "Moderators", "0", 0, 3) });
            s_Messages.Clear();
            await l_Conn.DispatchAsync("MESSAGE_CREATE", 5, Message("m10", CH_REQUEST, "200", "alex_vr", "!bsr x", p_Roles: new[] { ROLE_MOD }));
            await WaitUntil(() => s_Messages.Count >= 1);
            Check(s_Messages.FirstOrDefault()?.Sender.IsModerator == false, "role permission change is applied");

            Section("Zombie connection (no heartbeat ACK)");
            l_Conn.AutoAckHeartbeats = false;
            var l_Zombie = l_Conn;
            l_Conn = await NextConnection(p_Server, 5000);
            Check(l_Zombie.HeartbeatCount >= 1, "client noticed the missing ACK and reconnected");
            await l_Conn.SendAsync(Hello(400));
            l_Resume = await l_Conn.NextAsync();
            Check(l_Resume.Value<int>("op") == 6 && l_Resume["d"]?.Value<string>("session_id") == "sess-2", "and resumed the new session");
            await l_Conn.DispatchAsync("RESUMED", 5, new JObject());

            Section("New token from the settings page");
            l_Service.WebPageOnPost(new Dictionary<string, string>
            {
                ["fluxer_enabled"]      = "on",
                ["fluxer_twitch"]       = "on",
                ["fluxer_token"]        = Uri.EscapeDataString("Bot" + TOKEN_2),
                ["fluxer_channels"]     = "song-requests",
                ["fluxer_cansend"]      = "on",
                ["fluxer_stripprefix"]  = "on",
                ["fluxer_apibase"]      = Uri.EscapeDataString(ApiUrl(p_Server))
            });
            Check(FluxerConfig.Instance.BotToken == TOKEN_2, "pasted 'Bot' prefix removed from the token");
            await l_Conn.WaitClosedAsync();
            Check(l_Conn.ClientCloseStatus == System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "old session closed normally");
            l_Conn = await NextConnection(p_Server);
            await l_Conn.SendAsync(Hello(400));
            l_Identify = await l_Conn.NextAsync();
            Check(l_Identify.Value<int>("op") == 2 && l_Identify["d"].Value<string>("token") == TOKEN_2, "reconnects and identifies with the new token");
            Check(p_Server.LastGatewayBotAuthorization == "Bot " + TOKEN_2, "HTTP uses the new token");

            Section("Rejected token");
            var l_SystemBefore = s_System.Count;
            await l_Conn.CloseAsync(4004, "Invalid token");
            await WaitUntil(() => s_System.Count > l_SystemBefore);
            Check(s_System.Count(x => x.StartsWith("Bot token refused")) == 1, "streamer is told once that the token was refused");
            var l_Again = await TryNextConnection(p_Server, 2000);
            Check(l_Again == null, "no reconnect loop after a rejected token");

            Section("Stop");
            l_Service.WebPageOnPost(new Dictionary<string, string>
            {
                ["fluxer_enabled"] = "on", ["fluxer_twitch"] = "on", ["fluxer_token"] = Uri.EscapeDataString(TOKEN), ["fluxer_channels"] = "song-requests", ["fluxer_apibase"] = Uri.EscapeDataString(ApiUrl(p_Server))
            });
            l_Conn = await NextConnection(p_Server);
            await l_Conn.SendAsync(Hello(400));
            await l_Conn.NextAsync();
            await l_Conn.DispatchAsync("READY", 1, new JObject { ["session_id"] = "sess-3", ["user"] = new JObject { ["id"] = BOT_ID, ["username"] = "requestbot" } });
            await l_Conn.DispatchAsync("GUILD_CREATE", 2, GuildCreate());
            await WaitUntil(() => l_Service.Channels.Count == 1);
            var l_LeftBefore = s_Left.Count;
            l_Service.Stop();
            await l_Conn.WaitClosedAsync();
            Check(l_Conn.ClientCloseStatus == System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "Stop closes the gateway normally");
            Check(s_Left.Count == l_LeftBefore + 1 && l_Service.Channels.Count == 0, "Stop leaves the channels");
            Check(await TryNextConnection(p_Server, 1500) == null, "nothing reconnects after Stop");

            Section("No token");
            FluxerConfig.Instance.BotToken = "";
            var l_Calls = p_Server.GatewayBotCalls;
            var l_SystemBeforeNoToken = s_System.Count;
            l_Service.Start();
            await Task.Delay(500);
            Check(p_Server.GatewayBotCalls == l_Calls, "without a token the service stays idle");
            Check(s_System.Count == l_SystemBeforeNoToken + 1 && s_System.Last().StartsWith("No bot token set"), "and says once that the token is missing");
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: false, p_Token: ""));
            Check(s_System.Count == l_SystemBeforeNoToken + 1, "saving again without a token doesn't repeat it");
            l_Service.Stop();

            Section("Turn Fluxer off and on from the settings page");
            FluxerConfig.Instance.BotToken = TOKEN;
            l_Service.Start();
            l_Conn = await NextConnection(p_Server);
            await l_Conn.SendAsync(Hello(400));
            await l_Conn.NextAsync();
            await l_Conn.DispatchAsync("READY", 1, new JObject { ["session_id"] = "sess-4", ["user"] = new JObject { ["id"] = BOT_ID, ["username"] = "requestbot" } });
            await l_Conn.DispatchAsync("GUILD_CREATE", 2, GuildCreate());
            await WaitUntil(() => l_Service.Channels.Count == 1);
            var l_SystemBeforeOff = s_System.Count;
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: false, p_Twitch: true));
            await l_Conn.WaitClosedAsync();
            Check(!FluxerConfig.Instance.FluxerEnabled, "unticked Fluxer box saved as off");
            Check(l_Conn.ClientCloseStatus == System.Net.WebSockets.WebSocketCloseStatus.NormalClosure && l_Service.Channels.Count == 0, "turning Fluxer off disconnects and leaves the channels");
            Check(await TryNextConnection(p_Server, 1500) == null, "nothing reconnects while Fluxer is off");
            Check(s_System.Count == l_SystemBeforeOff, "turning Fluxer off posts nothing in chat");
            Check(!l_Service.WebPageHTMLForm().Contains("id=\"fluxer_enabled\" checked"), "form shows the Fluxer box unticked");

            l_Service.Stop();
            l_Calls = p_Server.GatewayBotCalls;
            l_Service.Start();
            await Task.Delay(500);
            Check(p_Server.GatewayBotCalls == l_Calls, "with Fluxer off, the next game start doesn't connect either");

            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: true));
            l_Conn = await NextConnection(p_Server);
            Check(FluxerConfig.Instance.FluxerEnabled && l_Conn != null, "ticking Fluxer again connects right away");

            Section("Fluxer setup help in chat");
            await l_Conn.SendAsync(Hello(400));
            await l_Conn.NextAsync();
            var l_SystemBeforeSetup = s_System.Count;
            await l_Conn.DispatchAsync("READY", 1, new JObject { ["session_id"] = "sess-5", ["user"] = new JObject { ["id"] = BOT_ID, ["username"] = "requestbot" }, ["guilds"] = new JArray() });
            await WaitUntil(() => s_System.Count > l_SystemBeforeSetup);
            Check(s_System.Count == l_SystemBeforeSetup + 1 && s_System.Last().StartsWith("Not in a server yet"), "bot in no server: says so once");

            s_Joined.Clear();
            await l_Conn.DispatchAsync("GUILD_CREATE", 2, GuildCreate());
            await WaitUntil(() => s_Joined.Count >= 1);
            Check(s_Joined.SequenceEqual(new[] { "#song-requests" }) && s_System.Count == l_SystemBeforeSetup + 1, "bot added to a server: joins, nothing else to say");

            s_Left.Clear();
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: true, p_Channels: "song-request"));
            Check(s_Left.Contains("#song-requests"), "misspelled channel: the old one is left");
            Check(s_System.Count == l_SystemBeforeSetup + 2 && s_System.Last() == "Request channel not found: song-request. Check the names in the Fluxer Settings card", $"and the typo is pointed out (got: {s_System.Last()})");
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: true, p_Channels: "song-request"));
            Check(s_System.Count == l_SystemBeforeSetup + 2, "saving the same typo again doesn't repeat it");
            s_Joined.Clear();
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: true));
            Check(s_Joined.SequenceEqual(new[] { "#song-requests" }) && s_System.Count == l_SystemBeforeSetup + 2, "fixed: joins, nothing else to say");

            s_Left.Clear();
            s_Joined.Clear();
            await l_Conn.DispatchAsync("GUILD_DELETE", 3, new JObject { ["id"] = GUILD, ["unavailable"] = true });
            await l_Conn.DispatchAsync("GUILD_CREATE", 4, GuildCreate());
            await Task.Delay(300);
            Check(s_Left.IsEmpty && s_Joined.IsEmpty && s_System.Count == l_SystemBeforeSetup + 2 && l_Service.Channels.Count == 1, "a short outage on Fluxer's side is silent");

            l_Service.Stop();
            await l_Conn.WaitClosedAsync();

            Section("Wrong self-hosted API URL");
            var l_SystemBeforeApi = s_System.Count;
            l_Service.Start();
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: false, p_ApiBase: p_Server.BaseUrl + "/oops"));
            await Task.Delay(2500);
            var l_Stray = await TryNextConnection(p_Server, 100);
            Check(l_Stray == null, "no gateway connection without a working API (the token isn't sent elsewhere)");
            Check(s_System.Count == l_SystemBeforeApi + 1 && s_System.Last() == $"Can't reach Fluxer at {p_Server.BaseUrl}/oops: check the API URL in the Fluxer Settings card", $"says once that the API can't be reached, while retrying (got: {s_System.Last()})");
            l_Service.WebPageOnPost(SettingsPost(p_Server, p_Fluxer: true, p_Twitch: false));
            l_Conn = await NextConnection(p_Server);
            Check(l_Conn != null, "fixed URL: connects");
            l_Service.Stop();
            await l_Conn.WaitClosedAsync();

            Section("Token refused by the API");
            var l_SystemBefore401 = s_System.Count;
            p_Server.GatewayBotStatus = 401;
            var l_CallsBefore401 = p_Server.GatewayBotCalls;
            l_Service.Start();
            await WaitUntil(() => s_System.Count > l_SystemBefore401);
            await Task.Delay(1000);
            Check(s_System.Count == l_SystemBefore401 + 1 && s_System.Last().StartsWith("Bot token refused"), "a 401 says once that the token was refused");
            Check(p_Server.GatewayBotCalls == l_CallsBefore401 + 1, "and stops instead of retrying");
            p_Server.GatewayBotStatus = 200;
            l_Service.Stop();

            RunTwitchTests(l_Service);
        }

        private static void RunTwitchTests(FluxerService p_Service)
        {
            TwitchControl.SettingsFilePath = Path.Combine(Path.GetDirectoryName(FluxerConfig.FilePath), "TwitchSettings.json");
            void SetTwitchChannel(string p_Name) => File.WriteAllText(TwitchControl.SettingsFilePath, new JObject
            {
                ["TokenChat"]   = "",
                ["Channels"]    = p_Name == null ? new JArray() : new JArray(new JObject { ["Name"] = p_Name, ["CanSendMessages"] = true })
            }.ToString());

            Section("Twitch off at game start");
            var l_Twitch    = new CP_SDK.Chat.Services.Twitch.TwitchService();
            var l_Chat      = new ConcurrentQueue<string>();
            l_Twitch.OnSystemMessage += (s, m) => l_Chat.Enqueue(m);   /// stands for BeatSaberPlus' chat multiplexer
            CP_SDK.Chat.Service.MultiplexerForTests = new CP_SDK.Chat.Services.ChatServiceMultiplexer(new List<IChatService> { l_Twitch, p_Service });
            SetTwitchChannel(null);

            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            Check(l_Chat.Count == 1, "baseline: BeatSaberPlus' Twitch posts the invalid token error");
            l_Chat.Clear();

            FluxerConfig.Instance.FluxerEnabled = false;
            FluxerConfig.Instance.TwitchEnabled = false;
            FluxerConfig.Instance.Save();
            TwitchControl.ResetForTests();
            l_Twitch.Start();       /// BeatSaberPlus starts Twitch, then Fluxer
            p_Service.Start();
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            l_Twitch.WebPageOnPost(new Dictionary<string, string>());
            l_Twitch.SystemMessageForTests("Your Twitch token is missing permission channel:read:redemptions");
            Check(l_Chat.IsEmpty, "Twitch off: nothing from Twitch in chat");
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(true);
            Check(!l_Twitch.ConnectedForTests, "Twitch off: doesn't connect, even with a valid token");
            Check(l_Twitch.StopCountForTests == 0 && l_Twitch.StartCountForTests == 1, "Twitch isn't restarted at game start");
            p_Service.Stop();

            Section("Twitch turned on, not set up");
            Check(!p_Service.WebPageHTMLForm().Contains("id=\"fluxer_twitch\" checked"), "form shows the Twitch box unticked");
            l_Twitch.WebPageOnPost(new Dictionary<string, string>());   /// BeatSaberPlus calls Twitch's handler before ours
            p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: true));
            Check(FluxerConfig.Instance.TwitchEnabled, "ticked Twitch box saved as on");
            Check(l_Twitch.StopCountForTests == 1 && l_Twitch.StartCountForTests == 2, "Twitch restarted so it checks its token");
            Check(l_Chat.Count == 1 && l_Chat.Last().StartsWith("Not set up yet: add your token and channel"), $"one line says what's missing (got: {string.Join(" | ", l_Chat)})");
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            l_Twitch.WebPageOnPost(new Dictionary<string, string>());
            p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: true));
            Check(l_Chat.Count == 1, "BeatSaberPlus' own token and channel errors don't repeat it");

            Section("Twitch set up step by step");
            l_Twitch.TokenForTests = "oauth:abc";
            p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: true));
            Check(l_Chat.Count == 2 && l_Chat.Last().StartsWith("No channel set"), "token added: only the channel is still missing");
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            Check(l_Chat.Count == 3 && l_Chat.Last().Contains("token is invalid/expired"), "a set but wrong token is reported, once");
            l_Twitch.TokenForTests = "oauth:def";
            p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: true));
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            Check(l_Chat.Count == 4 && l_Chat.Last().Contains("token is invalid/expired"), "a new token that's also wrong is reported again");
            SetTwitchChannel("mychannel");
            p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: true));
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(true);
            Check(l_Chat.Count == 4 && l_Twitch.ConnectedForTests, "channel added: connects, nothing else to say");

            Section("Twitch turned off again");
            var l_StopsBefore = l_Twitch.StopCountForTests;
            l_Twitch.WebPageOnPost(new Dictionary<string, string>());
            l_Twitch.PostFromBackgroundOnStopForTests = true;
            var l_Save = Task.Run(() => p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: false)));
            Check(l_Save.Wait(5000), "no freeze when Twitch posts from its own thread while being stopped");
            l_Twitch.PostFromBackgroundOnStopForTests = false;
            Check(!FluxerConfig.Instance.TwitchEnabled && JObject.Parse(File.ReadAllText(FluxerConfig.FilePath)).Value<bool>("TwitchEnabled") == false, "unticked Twitch box saved to disk as off");
            Check(l_Twitch.StopCountForTests == l_StopsBefore + 1 && !l_Twitch.ConnectedForTests, "disconnects right away (BeatSaberPlus shows the channels being left)");
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(true);
            l_Twitch.HelixAPI.RaiseTokenValidateForTests(false);
            l_Twitch.WebPageOnPost(new Dictionary<string, string>());
            l_Twitch.SystemMessageForTests("anything");
            Check(!l_Twitch.ConnectedForTests && l_Chat.Count == 4, "then no connection and nothing in chat");
            var l_Restarts = l_Twitch.StopCountForTests;
            p_Service.WebPageOnPost(SettingsPost(null, p_Fluxer: false, p_Twitch: false));
            Check(l_Twitch.StopCountForTests == l_Restarts, "saving without touching the Twitch box doesn't restart Twitch");

            Section("Twitch on at game start, not set up");
            TwitchControl.ResetForTests();
            var l_Twitch2   = new CP_SDK.Chat.Services.Twitch.TwitchService();
            var l_Chat2     = new ConcurrentQueue<string>();
            l_Twitch2.OnSystemMessage += (s, m) => l_Chat2.Enqueue(m);
            CP_SDK.Chat.Service.MultiplexerForTests = new CP_SDK.Chat.Services.ChatServiceMultiplexer(new List<IChatService> { l_Twitch2, p_Service });
            SetTwitchChannel(null);
            FluxerConfig.Instance.TwitchEnabled = true;
            TwitchControl.OnServicesStarted();
            l_Twitch2.HelixAPI.RaiseTokenValidateForTests(false);
            Check(l_Chat2.Count == 1 && l_Chat2.Last().StartsWith("Not set up yet"), "one line says what's missing, instead of BeatSaberPlus' token error");
            Check(l_Twitch2.StopCountForTests == 0, "Twitch isn't restarted at game start");
            TwitchControl.OnServicesStarted();
            Check(l_Chat2.Count == 1, "starting the same services again changes nothing");

            Section("BeatSaberPlus re-creates its chat services");
            FluxerConfig.Instance.TwitchEnabled = false;
            var l_Twitch3   = new CP_SDK.Chat.Services.Twitch.TwitchService();
            var l_Chat3     = new ConcurrentQueue<string>();
            l_Twitch3.OnSystemMessage += (s, m) => l_Chat3.Enqueue(m);
            CP_SDK.Chat.Service.MultiplexerForTests = new CP_SDK.Chat.Services.ChatServiceMultiplexer(new List<IChatService> { l_Twitch3, p_Service });
            TwitchControl.OnServicesStarted();
            l_Twitch3.HelixAPI.RaiseTokenValidateForTests(true);
            l_Twitch3.SystemMessageForTests("anything");
            Check(!l_Twitch3.ConnectedForTests && l_Chat3.IsEmpty, "the new Twitch is switched off too");
            FluxerConfig.Instance.TwitchEnabled = true;
            TwitchControl.OnSettingsSaved();
            Check(l_Twitch3.StopCountForTests == 1 && l_Twitch3.StartCountForTests == 1 && l_Chat3.Count == 1 && l_Chat3.Last().StartsWith("Not set up yet"), "and switches back on with one notice");
        }

        private static Dictionary<string, string> SettingsPost(FakeFluxer p_Server, bool p_Fluxer, bool p_Twitch, string p_Token = TOKEN, string p_Channels = "song-requests", string p_ApiBase = null)
        {
            var l_Post = new Dictionary<string, string>
            {
                ["fluxer_token"]    = Uri.EscapeDataString(p_Token),
                ["fluxer_channels"] = p_Channels,
                ["fluxer_cansend"]  = "on",
                ["fluxer_apibase"]  = Uri.EscapeDataString(p_ApiBase ?? (p_Server != null ? ApiUrl(p_Server) : FluxerConfig.Instance.ApiBaseUrl))
            };

            /// Like a browser: unticked boxes are left out
            if (p_Fluxer) l_Post["fluxer_enabled"] = "on";
            if (p_Twitch) l_Post["fluxer_twitch"]  = "on";

            return l_Post;
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private static string ApiUrl(FakeFluxer p_Server) => p_Server.BaseUrl;

        private static JObject Hello(int p_Interval) => new JObject { ["op"] = 10, ["d"] = new JObject { ["heartbeat_interval"] = p_Interval } };

        private static JObject Role(string p_Id, string p_Name, string p_Permissions, int p_Color, int p_Position)
            => new JObject { ["id"] = p_Id, ["name"] = p_Name, ["permissions"] = p_Permissions, ["color"] = p_Color, ["position"] = p_Position, ["hoist"] = false };

        private static JObject GuildCreate() => new JObject
        {
            ["id"]          = GUILD,
            ["properties"]  = new JObject { ["id"] = GUILD, ["name"] = "Friends", ["owner_id"] = OWNER },
            ["roles"]       = new JArray(
                Role(GUILD,      "@everyone",  "3072",                     0,        0),
                Role(ROLE_MOD,   "Moderators", (1UL << 13).ToString(),     0,        3),
                Role(ROLE_COLOR, "Blue",       "0",                        0x3498DB, 2)),
            ["channels"]    = new JArray(
                new JObject { ["id"] = CH_GENERAL, ["guild_id"] = GUILD, ["type"] = 0, ["name"] = "general" },
                new JObject { ["id"] = CH_REQUEST, ["guild_id"] = GUILD, ["type"] = 0, ["name"] = "song-requests" },
                new JObject { ["id"] = "12",       ["guild_id"] = GUILD, ["type"] = 4, ["name"] = "song-requests-category" }),
            ["members"]     = new JArray(),
            ["member_count"] = 5
        };

        private static JObject Message(string p_Id, string p_Channel, string p_AuthorId, string p_Username, string p_Content,
                                       bool p_Bot = false, string p_Nick = null, string[] p_Roles = null)
        {
            var l_Author = new JObject { ["id"] = p_AuthorId, ["username"] = p_Username, ["discriminator"] = "0001", ["global_name"] = null, ["flags"] = 0 };
            if (p_Bot)
                l_Author["bot"] = true;

            return new JObject
            {
                ["id"]          = p_Id,
                ["channel_id"]  = p_Channel,
                ["guild_id"]    = GUILD,
                ["channel_type"] = 0,
                ["author"]      = l_Author,
                ["member"]      = new JObject { ["nick"] = p_Nick, ["roles"] = new JArray(p_Roles ?? new string[0]), ["joined_at"] = "2026-01-01T00:00:00Z" },
                ["type"]        = 0,
                ["flags"]       = 0,
                ["content"]     = p_Content,
                ["timestamp"]   = "2026-12-03T10:00:00Z",
                ["mentions"]    = new JArray(),
                ["mention_roles"] = new JArray(),
                ["mention_everyone"] = false,
                ["attachments"] = new JArray(),
                ["embeds"]      = new JArray()
            };
        }

        private static async Task<GatewayConnection> NextConnection(FakeFluxer p_Server, int p_TimeoutMs = 5000)
        {
            var l_Connection = await TryNextConnection(p_Server, p_TimeoutMs);
            if (l_Connection == null)
                throw new TimeoutException("client did not connect to the gateway");
            return l_Connection;
        }

        private static async Task<GatewayConnection> TryNextConnection(FakeFluxer p_Server, int p_TimeoutMs)
        {
            using var l_CTS = new CancellationTokenSource(p_TimeoutMs);
            try { return await p_Server.Connections.Reader.ReadAsync(l_CTS.Token); }
            catch (OperationCanceledException) { return null; }
        }

        private static async Task<FakeFluxer.Post> NextPost(FakeFluxer p_Server)
        {
            using var l_CTS = new CancellationTokenSource(5000);
            return await p_Server.Posts.Reader.ReadAsync(l_CTS.Token);
        }

        private static async Task WaitUntil(Func<bool> p_Condition, int p_TimeoutMs = 3000)
        {
            var l_End = DateTime.UtcNow.AddMilliseconds(p_TimeoutMs);
            while (!p_Condition() && DateTime.UtcNow < l_End)
                await Task.Delay(20);
        }

        private static void Section(string p_Name) => Console.WriteLine($"\n== {p_Name}");

        private static void Check(bool p_Condition, string p_What)
        {
            ++s_Checks;
            if (p_Condition)
                Console.WriteLine("  PASS  " + p_What);
            else
                Fail(p_What);
        }

        private static void Fail(string p_What)
        {
            ++s_Failures;
            Console.WriteLine("  FAIL  " + p_What);
        }
    }
}
