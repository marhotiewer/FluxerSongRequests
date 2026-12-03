using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FluxerSongRequests.Gateway
{
    /// <summary>The API answered 401 to the bot token</summary>
    internal sealed class FluxerTokenRefusedException : Exception
    {
    }

    /// <summary>A self-hosted API URL that doesn't answer like a Fluxer API</summary>
    internal sealed class FluxerApiUnreachableException : Exception
    {
        internal FluxerApiUnreachableException(string p_ApiBase) : base(p_ApiBase) { }
    }

    /// <summary>
    /// The few Fluxer HTTP API calls the service needs. Messages are sent one at a time, in order, and 429s are retried.
    /// </summary>
    internal sealed class FluxerRest : IDisposable
    {
        internal const string FALLBACK_GATEWAY_URL = "wss://gateway.fluxer.app";

        private static readonly string s_UserAgent = $"FluxerSongRequests-BeatSaberPlus (BSIPA mod, {typeof(FluxerRest).Assembly.GetName().Version.ToString(3)})";

        private readonly HttpClient                                     m_Client;
        private readonly string                                         m_ApiBase;
        private readonly bool                                           m_IsOfficialApi;
        private readonly BlockingCollection<(string Channel, string Content)> m_Outgoing = new BlockingCollection<(string, string)>(100);
        private readonly CancellationTokenSource                        m_CTS     = new CancellationTokenSource();
        private readonly Task                                           m_SendTask;

        /// <summary>Raised when a message could not be sent: channel ID and HTTP status</summary>
        internal event Action<string, HttpStatusCode> OnSendFailed;

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        internal FluxerRest(string p_ApiBase, string p_Token)
        {
            m_ApiBase       = p_ApiBase;
            m_IsOfficialApi = p_ApiBase == FluxerConfig.DEFAULT_API_BASE_URL;
            m_Client    = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            m_Client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bot " + p_Token);
            m_Client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", s_UserAgent);

            m_SendTask = Task.Run(SendLoop);
        }

        public void Dispose()
        {
            m_CTS.Cancel();
            m_Outgoing.CompleteAdding();

            try { m_SendTask.Wait(2000); }
            catch { }

            m_Client.Dispose();
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>
        /// GET /v1/gateway/bot. Throws FluxerTokenRefusedException on a 401. Any other failure falls back to the
        /// official gateway for the official API, and throws FluxerApiUnreachableException for a self-hosted one:
        /// its gateway can't be guessed, and the token must not be sent to another instance.
        /// </summary>
        internal async Task<string> GetGatewayUrl(CancellationToken p_Token)
        {
            string l_Problem;
            try
            {
                using (var l_Response = await m_Client.GetAsync(m_ApiBase + "/v1/gateway/bot", p_Token).ConfigureAwait(false))
                {
                    if (l_Response.StatusCode == HttpStatusCode.Unauthorized)
                        throw new FluxerTokenRefusedException();

                    if (l_Response.IsSuccessStatusCode)
                    {
                        var l_Body  = await l_Response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        var l_Url   = JObject.Parse(l_Body).Value<string>("url");
                        if (!string.IsNullOrEmpty(l_Url))
                            return l_Url;

                        l_Problem = "no gateway URL in the answer";
                    }
                    else
                        l_Problem = $"answered {(int)l_Response.StatusCode}";
                }
            }
            catch (Exception l_Exception) when (!(l_Exception is FluxerTokenRefusedException) && !p_Token.IsCancellationRequested)
            {
                l_Problem = l_Exception.Message;
            }

            Log.Warning($"GET {m_ApiBase}/v1/gateway/bot: {l_Problem}");

            if (m_IsOfficialApi)
                return FALLBACK_GATEWAY_URL;

            throw new FluxerApiUnreachableException(m_ApiBase);
        }

        /// <summary>
        /// Queue a message for POST /v1/channels/{id}/messages
        /// </summary>
        internal void QueueMessage(string p_ChannelId, string p_Content)
        {
            if (!m_Outgoing.TryAdd((p_ChannelId, p_Content)))
                Log.Warning("Outgoing message queue is full, dropping a message");
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private async Task SendLoop()
        {
            try
            {
                foreach (var l_Item in m_Outgoing.GetConsumingEnumerable(m_CTS.Token))
                {
                    try
                    {
                        await SendMessage(l_Item.Channel, l_Item.Content).ConfigureAwait(false);
                    }
                    catch (Exception l_Exception) when (!m_CTS.IsCancellationRequested)
                    {
                        Log.Warning("Failed to send a message: " + l_Exception.Message);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task SendMessage(string p_ChannelId, string p_Content)
        {
            var l_Body = new JObject
            {
                ["content"]          = p_Content,
                /// Never let a reply ping anyone (requesters can put @everyone in song searches...)
                ["allowed_mentions"] = new JObject { ["parse"] = new JArray() }
            }.ToString(Newtonsoft.Json.Formatting.None);

            for (int l_Attempt = 0; l_Attempt < 4; ++l_Attempt)
            {
                using (var l_Content = new StringContent(l_Body, Encoding.UTF8, "application/json"))
                using (var l_Response = await m_Client.PostAsync($"{m_ApiBase}/v1/channels/{p_ChannelId}/messages", l_Content, m_CTS.Token).ConfigureAwait(false))
                {
                    if (l_Response.IsSuccessStatusCode)
                        return;

                    if ((int)l_Response.StatusCode == 429)
                    {
                        var l_Wait = await GetRetryAfter(l_Response).ConfigureAwait(false);
                        Log.Info($"Rate limited, retrying in {l_Wait.TotalSeconds:0.###} s");
                        await Task.Delay(l_Wait, m_CTS.Token).ConfigureAwait(false);
                        continue;
                    }

                    if ((int)l_Response.StatusCode >= 500)
                    {
                        await Task.Delay(1000 * (l_Attempt + 1), m_CTS.Token).ConfigureAwait(false);
                        continue;
                    }

                    var l_Error = await l_Response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Log.Warning($"Sending to channel {p_ChannelId} failed: {(int)l_Response.StatusCode} {l_Error}");
                    OnSendFailed?.Invoke(p_ChannelId, l_Response.StatusCode);
                    return;
                }
            }

            Log.Warning($"Giving up sending a message to channel {p_ChannelId}");
        }

        private static async Task<TimeSpan> GetRetryAfter(HttpResponseMessage p_Response)
        {
            double l_Seconds = 1;

            try
            {
                var l_Body = await p_Response.Content.ReadAsStringAsync().ConfigureAwait(false);
                var l_Value = JObject.Parse(l_Body).Value<double?>("retry_after");
                if (l_Value.HasValue)
                    l_Seconds = l_Value.Value;
            }
            catch
            {
                if (p_Response.Headers.TryGetValues("Retry-After", out var l_Values))
                {
                    foreach (var l_Header in l_Values)
                    {
                        if (double.TryParse(l_Header, NumberStyles.Float, CultureInfo.InvariantCulture, out var l_Parsed))
                            l_Seconds = l_Parsed;
                    }
                }
            }

            return TimeSpan.FromSeconds(Math.Max(0.05, Math.Min(l_Seconds, 60)));
        }
    }
}
