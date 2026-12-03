using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;

namespace FluxerSongRequests.Web
{
    /// <summary>
    /// The "Fluxer Settings" and "Chat Platforms" cards on BeatSaberPlus' chat settings page (http://localhost:8339 by default).
    /// Services' cards are listed in order and Fluxer comes last, so Chat Platforms sits at the bottom, above Global Settings.
    /// The page posts every field of every service to WebPageOnPost; ours are prefixed with fluxer_.
    /// </summary>
    internal static class FluxerWebPage
    {
        /// <summary>VIEW_CHANNEL (1 &lt;&lt; 10) + SEND_MESSAGES (1 &lt;&lt; 11)</summary>
        internal const string BOT_PERMISSIONS = "3072";

        internal static string HTMLForm(FluxerConfig p_Config)
        {
            return FORM
                .Replace("{FLUXER_ENABLED}",        p_Config.FluxerEnabled ? "checked" : "")
                .Replace("{FLUXER_TWITCH}",         p_Config.TwitchEnabled ? "checked" : "")
                .Replace("{FLUXER_TOKEN}",          Html(p_Config.BotToken))
                .Replace("{FLUXER_CHANNELS}",       Html(string.Join(", ", p_Config.Channels)))
                .Replace("{FLUXER_CANSEND}",        p_Config.CanSendMessages ? "checked" : "")
                .Replace("{FLUXER_STRIPPREFIX}",    p_Config.StripReplyPrefix ? "checked" : "")
                .Replace("{FLUXER_BROADCASTERS}",   Html(string.Join(", ", p_Config.BroadcasterUserIds)))
                .Replace("{FLUXER_APIBASE}",        Html(p_Config.ApiBaseUrl))
                .Replace("{FLUXER_SHOWADVANCED}",   p_Config.BroadcasterUserIds.Count > 0 || p_Config.NormalizedApiBaseUrl != FluxerConfig.DEFAULT_API_BASE_URL ? "checked" : "")
                .Replace("{FLUXER_PERMISSIONS}",    BOT_PERMISSIONS);
        }

        internal static void OnPost(FluxerService p_Service, FluxerConfig p_Config, Dictionary<string, string> p_PostData)
        {
            /// Only react when our card was on the submitted page
            if (!p_PostData.ContainsKey("fluxer_token"))
                return;

            var l_OldToken      = p_Config.BotToken;
            var l_OldApi        = p_Config.NormalizedApiBaseUrl;
            var l_OldEnabled    = p_Config.FluxerEnabled;
            var l_OldTwitch     = p_Config.TwitchEnabled;

            /// Unchecked checkboxes are not posted at all
            p_Config.FluxerEnabled      = false;
            p_Config.TwitchEnabled      = false;
            p_Config.CanSendMessages    = false;
            p_Config.StripReplyPrefix   = false;

            foreach (var l_Pair in p_PostData)
            {
                var l_Value = Decode(l_Pair.Value);
                switch (l_Pair.Key)
                {
                    case "fluxer_enabled":      p_Config.FluxerEnabled      = IsChecked(l_Value);   break;
                    case "fluxer_twitch":       p_Config.TwitchEnabled      = IsChecked(l_Value);   break;
                    case "fluxer_token":        p_Config.BotToken           = new string(l_Value.Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)).ToArray()); break;
                    case "fluxer_channels":     p_Config.Channels           = SplitList(l_Value);   break;
                    case "fluxer_broadcasters": p_Config.BroadcasterUserIds = SplitList(l_Value);   break;
                    case "fluxer_apibase":      p_Config.ApiBaseUrl         = l_Value.Trim();       break;
                    case "fluxer_cansend":      p_Config.CanSendMessages    = IsChecked(l_Value);   break;
                    case "fluxer_stripprefix":  p_Config.StripReplyPrefix   = IsChecked(l_Value);   break;
                }
            }

            /// "Bot " is the HTTP scheme, not part of the token
            if (p_Config.BotToken.StartsWith("Bot", StringComparison.Ordinal) && p_Config.BotToken.Length > 3 && char.IsDigit(p_Config.BotToken[3]))
                p_Config.BotToken = p_Config.BotToken.Substring(3);

            p_Config.Save();

            var l_Reconnect = l_OldToken != p_Config.BotToken || l_OldApi != p_Config.NormalizedApiBaseUrl || l_OldEnabled != p_Config.FluxerEnabled;
            Log.Info("Settings saved" + (l_Reconnect ? (p_Config.FluxerEnabled ? ", reconnecting" : ", disconnecting") : ""));
            p_Service.OnSettingsChanged(l_Reconnect);

            if (l_OldTwitch != p_Config.TwitchEnabled)
                TwitchSwitch.ApplyNow();
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private static string Decode(string p_Value)
            => Uri.UnescapeDataString((p_Value ?? string.Empty).Replace('+', ' '));

        private static bool IsChecked(string p_Value)
        {
            var l_Value = p_Value.Trim().ToLowerInvariant();
            return l_Value == "on" || l_Value == "true" || l_Value == "1";
        }

        private static List<string> SplitList(string p_Value)
            => p_Value.Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(x => x.Trim())
                      .Where(x => x.Length > 0)
                      .Distinct(StringComparer.OrdinalIgnoreCase)
                      .ToList();

        private static string Html(string p_Value)
            => WebUtility.HtmlEncode(p_Value ?? string.Empty);

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private const string FORM = @"<div class=""col-lg-4 card text-center md mx-auto"">
    <h5 class=""card-header"" style=""background-color: #4b55f2; color: white;"">Fluxer Settings</h5>
    <div class=""card-body"">
        <h5 class=""card-title"">Bot token</h5>
        <p><em>Fluxer: User Settings &rarr; Applications &rarr; create an application (e.g. &quot;Song Requests&quot;), then copy its bot token</em></p>
        <div class=""input-group mb-3"">
            <input type=""password"" id=""fluxer_token"" name=""fluxer_token"" value=""{FLUXER_TOKEN}"" class=""form-control"" placeholder=""1234567890.abcdef..."" oninput=""FluxerUpdateInvite()"" autocomplete=""off"">
            <a class=""btn btn-outline-secondary"" href=""javascript:TogglePasswordVis('fluxer_token', 'fluxer_tokenbutton')"" id=""fluxer_tokenbutton"">Show</a>
        </div>
        <div class=""d-grid gap-8 mb-3"">
            <a id=""fluxer_invite"" href=""#"" target=""_blank"" class=""btn btn-primary btn-lg"" style=""background-color: #4b55f2; border-color: #4b55f2;"">Add the bot to your server</a>
            <small id=""fluxer_invite_hint"" class=""text-muted""></small>
        </div>

        <h5 class=""card-title mt-4"">Request channels</h5>
        <p><em>Channel names or IDs, separated by commas. Leave empty to listen in every channel the bot can see.</em></p>
        <div class=""input-group mb-3"">
            <span class=""input-group-text"">Channels</span>
            <input type=""text"" id=""fluxer_channels"" name=""fluxer_channels"" value=""{FLUXER_CHANNELS}"" class=""form-control"" placeholder=""song-requests"">
        </div>

        <div class=""form-check text-start"">
            <input class=""form-check-input"" type=""checkbox"" name=""fluxer_cansend"" id=""fluxer_cansend"" {FLUXER_CANSEND}>
            <label class=""form-check-label"" for=""fluxer_cansend"">Bot can reply (request confirmations, queue status...)</label>
        </div>
        <div class=""form-check text-start"">
            <input class=""form-check-input"" type=""checkbox"" name=""fluxer_stripprefix"" id=""fluxer_stripprefix"" {FLUXER_STRIPPREFIX}>
            <label class=""form-check-label"" for=""fluxer_stripprefix"">Remove the leading ""!"" from BeatSaberPlus replies</label>
        </div>

        <br />
        <input class=""form-check-input"" type=""checkbox"" id=""fluxer_showadvanced"" onclick=""FluxerShowAdvanced()"" {FLUXER_SHOWADVANCED}>
        <label class=""form-check-label"" for=""fluxer_showadvanced"">Show advanced settings</label>

        <div id=""fluxer_advanced_settings"" class=""mt-3"">
            <h6 class=""card-title"">Streamer user IDs</h6>
            <p><em>The server owner is always the streamer. Add IDs here to give other accounts streamer rights. Server admins and members who can manage messages count as moderators.</em></p>
            <input type=""text"" id=""fluxer_broadcasters"" name=""fluxer_broadcasters"" value=""{FLUXER_BROADCASTERS}"" class=""form-control mb-3"" placeholder=""User IDs, separated by commas"">

            <h6 class=""card-title"">API URL</h6>
            <p><em>Only change this for a self-hosted Fluxer instance</em></p>
            <input type=""text"" id=""fluxer_apibase"" name=""fluxer_apibase"" value=""{FLUXER_APIBASE}"" class=""form-control"" placeholder=""https://api.fluxer.app"" oninput=""FluxerUpdateInvite()"">
        </div>
    </div>
</div>
<br/>
<div class=""col-lg-4 card text-center md mx-auto"">
    <h5 class=""card-header"">Chat Platforms</h5>
    <div class=""card-body"">
        <p><em>Platforms that are off don't connect or post in chat.</em></p>
        <div class=""form-check form-check-inline"">
            <input class=""form-check-input"" type=""checkbox"" name=""fluxer_enabled"" id=""fluxer_enabled"" {FLUXER_ENABLED}>
            <label class=""form-check-label"" for=""fluxer_enabled"">Fluxer</label>
        </div>
        <div class=""form-check form-check-inline"">
            <input class=""form-check-input"" type=""checkbox"" name=""fluxer_twitch"" id=""fluxer_twitch"" {FLUXER_TWITCH}>
            <label class=""form-check-label"" for=""fluxer_twitch"">Twitch</label>
        </div>
    </div>
</div>
<script>var g_FluxerPermissions = ""{FLUXER_PERMISSIONS}"";</script>";

        internal const string JS = @"function FluxerShowAdvanced() {
    var l_On = document.getElementById('fluxer_showadvanced').checked;
    document.getElementById('fluxer_advanced_settings').style.display = l_On ? 'block' : 'none';
}

function FluxerUpdateInvite() {
    var l_Token  = document.getElementById('fluxer_token').value.trim();
    var l_Api    = document.getElementById('fluxer_apibase').value.trim().replace(/\/+$/, '').replace(/\/v1$/, '');
    var l_Button = document.getElementById('fluxer_invite');
    var l_Hint   = document.getElementById('fluxer_invite_hint');
    var l_AppId  = l_Token.indexOf('.') > 0 ? l_Token.substring(0, l_Token.indexOf('.')) : '';

    if (l_Api == '')
        l_Api = 'https://api.fluxer.app';

    if (/^[0-9]+$/.test(l_AppId)) {
        l_Button.href = l_Api + '/v1/oauth2/authorize?client_id=' + l_AppId + '&scope=bot&permissions=' + g_FluxerPermissions;
        l_Button.classList.remove('disabled');
        l_Hint.textContent = 'Opens Fluxer so you can pick your server. You need Manage Server there.';
    } else {
        l_Button.href = '#';
        l_Button.classList.add('disabled');
        l_Hint.textContent = 'Paste the bot token first.';
    }
}

FluxerShowAdvanced();
FluxerUpdateInvite();";
    }
}
