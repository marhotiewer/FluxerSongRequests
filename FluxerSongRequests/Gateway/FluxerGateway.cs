using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FluxerSongRequests.Gateway
{
    /// <summary>
    /// Minimal Fluxer Gateway (WebSocket) client: Hello, Identify, heartbeats, Resume and reconnects.
    /// Protocol: https://docs.fluxer.app/gateway/overview/
    /// </summary>
    internal sealed class FluxerGateway
    {
        private const int OP_DISPATCH          = 0;
        private const int OP_HEARTBEAT         = 1;
        private const int OP_IDENTIFY          = 2;
        private const int OP_RESUME            = 6;
        private const int OP_RECONNECT         = 7;
        private const int OP_INVALID_SESSION   = 9;
        private const int OP_HELLO             = 10;
        private const int OP_HEARTBEAT_ACK     = 11;

        /// <summary>Close code used when we drop the socket ourselves but want to Resume (1000/1001 would end the session)</summary>
        private const WebSocketCloseStatus RESUMABLE_CLOSE = (WebSocketCloseStatus)4900;

        private enum EConnectionResult
        {
            Reconnect,
            ReconnectNow,
            Fatal,
            Stopped
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>Every Dispatch: event name and payload. Called from a background thread.</summary>
        internal event Action<string, JToken>   OnDispatch;
        /// <summary>The gateway refused us for good (bad token...): the client stops. The text is for the in-game chat.</summary>
        internal event Action<string>           OnFatal;
        /// <summary>A problem the client keeps retrying through. The text is for the in-game chat.</summary>
        internal event Action<string>           OnProblem;

        private const string TOKEN_REFUSED_TEXT = "Bot token refused: paste the current one in the Fluxer Settings card";

        private readonly Random     m_Random    = new Random();
        private readonly object     m_Lock      = new object();

        private string                  m_Token;
        private Func<CancellationToken, Task<string>> m_ResolveUrl;
        private CancellationTokenSource m_LifetimeCTS;
        private Task                    m_RunTask;
        private ClientWebSocket         m_Socket;
        private SemaphoreSlim           m_SendLock;

        private string  m_SessionId;
        private long?   m_Sequence;
        private volatile bool m_HeartbeatAcked = true;

        /// <summary>Delay before re-identifying after an Invalid Session, overridable for tests</summary>
        internal int InvalidSessionDelayMinMs = 1000;
        internal int InvalidSessionDelayMaxMs = 5000;
        /// <summary>First reconnect delay, doubles up to one minute</summary>
        internal int InitialReconnectDelayMs  = 1000;

        internal bool IsRunning { get { lock (m_Lock) return m_LifetimeCTS != null && !m_LifetimeCTS.IsCancellationRequested; } }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        /// <summary>
        /// Start connecting. p_ResolveUrl returns the Gateway URL (without query), called before each fresh connection.
        /// </summary>
        internal void Start(string p_Token, Func<CancellationToken, Task<string>> p_ResolveUrl)
        {
            lock (m_Lock)
            {
                StopLocked();

                m_Token         = p_Token;
                m_ResolveUrl    = p_ResolveUrl;
                m_SessionId     = null;
                m_Sequence      = null;
                m_LifetimeCTS   = new CancellationTokenSource();

                var l_Token = m_LifetimeCTS.Token;
                m_RunTask = Task.Run(() => RunLoop(l_Token));
            }
        }

        internal void Stop()
        {
            Task l_RunTask;
            lock (m_Lock)
            {
                l_RunTask = m_RunTask;
                StopLocked();
            }

            try { l_RunTask?.Wait(3000); }
            catch { }
        }

        private void StopLocked()
        {
            if (m_LifetimeCTS == null)
                return;

            var l_Socket    = m_Socket;
            var l_SendLock  = m_SendLock;

            /// Close before cancelling: cancelling a pending receive aborts the socket without a close frame.
            /// A normal close ends the session on the server, which is what we want when stopping.
            if (l_Socket != null && l_Socket.State == WebSocketState.Open)
            {
                try
                {
                    if (l_SendLock == null || l_SendLock.Wait(500))
                    {
                        try     { l_Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Stopping", CancellationToken.None).Wait(1000); }
                        finally { l_SendLock?.Release(); }
                    }
                }
                catch { }
            }

            m_LifetimeCTS.Cancel();

            if (l_Socket != null)
            {
                try { l_Socket.Abort(); }
                catch { }
            }

            m_LifetimeCTS   = null;
            m_RunTask       = null;
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private async Task RunLoop(CancellationToken p_Token)
        {
            var l_Delay = InitialReconnectDelayMs;

            while (!p_Token.IsCancellationRequested)
            {
                var l_StartTime = DateTime.UtcNow;
                var l_Result    = EConnectionResult.Reconnect;

                try
                {
                    l_Result = await RunConnection(p_Token).ConfigureAwait(false);
                }
                catch (FluxerTokenRefusedException)
                {
                    Fatal(TOKEN_REFUSED_TEXT);
                    break;
                }
                catch (FluxerApiUnreachableException l_Exception)
                {
                    if (p_Token.IsCancellationRequested)
                        break;

                    Problem($"Can't reach Fluxer at {l_Exception.Message}: check the API URL in the Fluxer Settings card");
                }
                catch (Exception l_Exception)
                {
                    if (p_Token.IsCancellationRequested)
                        break;

                    Log.Warning("Gateway connection error: " + l_Exception.Message);
                    Log.Debug(l_Exception.ToString());
                }

                if (l_Result == EConnectionResult.Fatal || l_Result == EConnectionResult.Stopped || p_Token.IsCancellationRequested)
                    break;

                /// A connection that held for a while resets the backoff
                if ((DateTime.UtcNow - l_StartTime).TotalSeconds > 60)
                    l_Delay = InitialReconnectDelayMs;

                var l_Wait = l_Result == EConnectionResult.ReconnectNow ? 250 : l_Delay + m_Random.Next(0, 500);
                if (l_Result != EConnectionResult.ReconnectNow)
                    l_Delay = Math.Min(l_Delay * 2, 60000);

                Log.Info($"Reconnecting to the Fluxer gateway in {l_Wait} ms");

                try { await Task.Delay(l_Wait, p_Token).ConfigureAwait(false); }
                catch (TaskCanceledException) { break; }
            }
        }

        private async Task<EConnectionResult> RunConnection(CancellationToken p_Token)
        {
            var l_Url = await m_ResolveUrl(p_Token).ConfigureAwait(false);
            l_Url += (l_Url.Contains("?") ? "&" : "?") + "v=1&encoding=json";

            using (var l_Socket = new ClientWebSocket())
            using (var l_ConnectionCTS = CancellationTokenSource.CreateLinkedTokenSource(p_Token))
            {
                var l_SendLock = new SemaphoreSlim(1, 1);

                using (var l_ConnectTimeout = CancellationTokenSource.CreateLinkedTokenSource(p_Token))
                {
                    l_ConnectTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                    Log.Info("Connecting to the Fluxer gateway");
                    await l_Socket.ConnectAsync(new Uri(l_Url), l_ConnectTimeout.Token).ConfigureAwait(false);
                }

                lock (m_Lock)
                {
                    if (p_Token.IsCancellationRequested)
                        return EConnectionResult.Stopped;

                    m_Socket    = l_Socket;
                    m_SendLock  = l_SendLock;
                }

                Task l_HeartbeatTask = null;
                try
                {
                    while (!l_ConnectionCTS.IsCancellationRequested)
                    {
                        var l_Raw = await ReceiveText(l_Socket, l_ConnectionCTS.Token).ConfigureAwait(false);
                        if (l_Raw == null)
                            return HandleClose(l_Socket.CloseStatus, l_Socket.CloseStatusDescription);

                        JObject l_Payload;
                        try
                        {
                            l_Payload = JObject.Parse(l_Raw);
                        }
                        catch (JsonException)
                        {
                            Log.Warning("Ignoring a gateway frame that is not JSON");
                            continue;
                        }

                        var l_Op = l_Payload.Value<int?>("op") ?? -1;
                        switch (l_Op)
                        {
                            case OP_HELLO:
                                var l_Interval = l_Payload["d"]?.Value<int?>("heartbeat_interval") ?? 41250;
                                m_HeartbeatAcked = true;
                                l_HeartbeatTask = HeartbeatLoop(l_Socket, l_SendLock, l_Interval, l_ConnectionCTS.Token);

                                if (m_SessionId != null && m_Sequence.HasValue)
                                    await SendResume(l_Socket, l_SendLock, l_ConnectionCTS.Token).ConfigureAwait(false);
                                else
                                    await SendIdentify(l_Socket, l_SendLock, l_ConnectionCTS.Token).ConfigureAwait(false);
                                break;

                            case OP_HEARTBEAT_ACK:
                                m_HeartbeatAcked = true;
                                break;

                            case OP_HEARTBEAT:
                                await SendHeartbeat(l_Socket, l_SendLock, l_ConnectionCTS.Token).ConfigureAwait(false);
                                break;

                            case OP_RECONNECT:
                                Log.Info("Gateway asked us to reconnect");
                                await CloseForResume(l_Socket).ConfigureAwait(false);
                                return EConnectionResult.ReconnectNow;

                            case OP_INVALID_SESSION:
                                Log.Info("Gateway session is no longer valid, identifying again");
                                m_SessionId = null;
                                m_Sequence  = null;
                                await Task.Delay(m_Random.Next(InvalidSessionDelayMinMs, InvalidSessionDelayMaxMs + 1), l_ConnectionCTS.Token).ConfigureAwait(false);
                                await SendIdentify(l_Socket, l_SendLock, l_ConnectionCTS.Token).ConfigureAwait(false);
                                break;

                            case OP_DISPATCH:
                                HandleDispatch(l_Payload);
                                break;
                        }
                    }

                    return EConnectionResult.Stopped;
                }
                catch (OperationCanceledException) when (p_Token.IsCancellationRequested)
                {
                    return EConnectionResult.Stopped;
                }
                catch (WebSocketException l_Exception)
                {
                    if (p_Token.IsCancellationRequested)
                        return EConnectionResult.Stopped;

                    /// Aborted by the heartbeat watchdog, or the network dropped
                    Log.Warning("Gateway connection lost: " + l_Exception.Message);
                    return EConnectionResult.Reconnect;
                }
                finally
                {
                    l_ConnectionCTS.Cancel();

                    lock (m_Lock)
                    {
                        if (m_Socket == l_Socket)
                        {
                            m_Socket    = null;
                            m_SendLock  = null;
                        }
                    }

                    if (l_HeartbeatTask != null)
                    {
                        try { await l_HeartbeatTask.ConfigureAwait(false); }
                        catch { }
                    }
                }
            }
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private void HandleDispatch(JObject p_Payload)
        {
            var l_Seq = p_Payload.Value<long?>("s");
            if (l_Seq.HasValue && (!m_Sequence.HasValue || l_Seq.Value > m_Sequence.Value))
                m_Sequence = l_Seq.Value;

            var l_Type = p_Payload.Value<string>("t");
            var l_Data = p_Payload["d"];

            if (l_Type == "READY")
            {
                m_SessionId = l_Data?.Value<string>("session_id");
                Log.Info("Gateway session ready");
            }
            else if (l_Type == "RESUMED")
                Log.Info("Gateway session resumed");

            try
            {
                OnDispatch?.Invoke(l_Type, l_Data);
            }
            catch (Exception l_Exception)
            {
                Log.Error("Error while handling " + l_Type);
                Log.Error(l_Exception);
            }
        }

        private EConnectionResult HandleClose(WebSocketCloseStatus? p_Status, string p_Description)
        {
            var l_Code = p_Status.HasValue ? (int)p_Status.Value : 0;
            Log.Info($"Gateway closed the connection: {l_Code} {p_Description}");

            switch (l_Code)
            {
                case 4004:
                    Fatal(TOKEN_REFUSED_TEXT);
                    return EConnectionResult.Fatal;

                case 4010:
                case 4011:
                case 4012:
                    Fatal($"Connection refused ({l_Code} {p_Description}): this mod may need an update");
                    return EConnectionResult.Fatal;

                case 4007:
                    /// Invalid sequence: start over with a new session
                    m_SessionId = null;
                    m_Sequence  = null;
                    return EConnectionResult.Reconnect;

                case 1000:
                case 1001:
                    /// A normal close ends the session
                    m_SessionId = null;
                    m_Sequence  = null;
                    return EConnectionResult.Reconnect;

                default:
                    return EConnectionResult.Reconnect;
            }
        }

        private void Fatal(string p_Message)
        {
            Log.Error(p_Message);

            try { OnFatal?.Invoke(p_Message); }
            catch (Exception l_Exception) { Log.Error(l_Exception); }
        }

        private void Problem(string p_Message)
        {
            Log.Warning(p_Message);

            try { OnProblem?.Invoke(p_Message); }
            catch (Exception l_Exception) { Log.Error(l_Exception); }
        }

        ////////////////////////////////////////////////////////////////////////////
        ////////////////////////////////////////////////////////////////////////////

        private async Task HeartbeatLoop(ClientWebSocket p_Socket, SemaphoreSlim p_SendLock, int p_IntervalMs, CancellationToken p_Token)
        {
            try
            {
                /// Spread the first beat over the interval, as the reference clients do
                await Task.Delay((int)(p_IntervalMs * m_Random.NextDouble()), p_Token).ConfigureAwait(false);

                while (!p_Token.IsCancellationRequested)
                {
                    if (!m_HeartbeatAcked)
                    {
                        /// Zombie connection: drop it and resume on a new one
                        Log.Warning("No heartbeat acknowledgement from the gateway, reconnecting");
                        try { p_Socket.Abort(); }
                        catch { }
                        return;
                    }

                    m_HeartbeatAcked = false;
                    await SendHeartbeat(p_Socket, p_SendLock, p_Token).ConfigureAwait(false);
                    await Task.Delay(p_IntervalMs, p_Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception l_Exception)
            {
                Log.Debug("Heartbeat loop ended: " + l_Exception.Message);
            }
        }

        private Task SendHeartbeat(ClientWebSocket p_Socket, SemaphoreSlim p_SendLock, CancellationToken p_Token)
        {
            var l_Payload = new JObject
            {
                ["op"] = OP_HEARTBEAT,
                ["d"]  = m_Sequence.HasValue ? new JValue(m_Sequence.Value) : JValue.CreateNull()
            };
            return Send(p_Socket, p_SendLock, l_Payload, p_Token);
        }

        private Task SendIdentify(ClientWebSocket p_Socket, SemaphoreSlim p_SendLock, CancellationToken p_Token)
        {
            Log.Info("Identifying with the Fluxer gateway");

            var l_Payload = new JObject
            {
                ["op"] = OP_IDENTIFY,
                ["d"]  = new JObject
                {
                    /// The gateway takes the raw token, without the "Bot " prefix
                    ["token"]       = m_Token,
                    ["properties"]  = new JObject
                    {
                        ["os"]      = "Windows",
                        ["browser"] = "FluxerSongRequests-BeatSaberPlus",
                        ["device"]  = "FluxerSongRequests-BeatSaberPlus"
                    },
                    /// We only need messages, guild/channel/role state; skip the noisy events
                    ["ignored_events"] = new JArray("TYPING_START", "PRESENCE_UPDATE", "VOICE_STATE_UPDATE",
                                                    "MESSAGE_REACTION_ADD", "MESSAGE_REACTION_REMOVE", "MESSAGE_REACTION_ADD_MANY",
                                                    "MESSAGE_REACTION_REMOVE_ALL", "MESSAGE_REACTION_REMOVE_EMOJI")
                }
            };
            return Send(p_Socket, p_SendLock, l_Payload, p_Token);
        }

        private Task SendResume(ClientWebSocket p_Socket, SemaphoreSlim p_SendLock, CancellationToken p_Token)
        {
            Log.Info("Resuming the Fluxer gateway session");

            var l_Payload = new JObject
            {
                ["op"] = OP_RESUME,
                ["d"]  = new JObject
                {
                    ["token"]       = m_Token,
                    ["session_id"]  = m_SessionId,
                    ["seq"]         = m_Sequence.Value
                }
            };
            return Send(p_Socket, p_SendLock, l_Payload, p_Token);
        }

        private static async Task Send(ClientWebSocket p_Socket, SemaphoreSlim p_SendLock, JObject p_Payload, CancellationToken p_Token)
        {
            var l_Bytes = Encoding.UTF8.GetBytes(p_Payload.ToString(Formatting.None));

            await p_SendLock.WaitAsync(p_Token).ConfigureAwait(false);
            try
            {
                await p_Socket.SendAsync(new ArraySegment<byte>(l_Bytes), WebSocketMessageType.Text, true, p_Token).ConfigureAwait(false);
            }
            finally
            {
                p_SendLock.Release();
            }
        }

        private static async Task CloseForResume(ClientWebSocket p_Socket)
        {
            try
            {
                using (var l_Timeout = new CancellationTokenSource(2000))
                    await p_Socket.CloseOutputAsync(RESUMABLE_CLOSE, "Reconnecting", l_Timeout.Token).ConfigureAwait(false);
            }
            catch { }

            try { p_Socket.Abort(); }
            catch { }
        }

        /// <summary>
        /// Read one whole text message, or null once the server closed the socket
        /// </summary>
        private static async Task<string> ReceiveText(ClientWebSocket p_Socket, CancellationToken p_Token)
        {
            var l_Buffer = new byte[16 * 1024];
            using (var l_Stream = new MemoryStream())
            {
                while (true)
                {
                    var l_Result = await p_Socket.ReceiveAsync(new ArraySegment<byte>(l_Buffer), p_Token).ConfigureAwait(false);

                    if (l_Result.MessageType == WebSocketMessageType.Close)
                    {
                        try
                        {
                            /// Echo the server's own code: answering with 1000 could look like we ended the session
                            using (var l_Timeout = new CancellationTokenSource(2000))
                                await p_Socket.CloseOutputAsync(l_Result.CloseStatus ?? RESUMABLE_CLOSE, string.Empty, l_Timeout.Token).ConfigureAwait(false);
                        }
                        catch { }

                        return null;
                    }

                    l_Stream.Write(l_Buffer, 0, l_Result.Count);

                    if (l_Result.EndOfMessage)
                    {
                        /// Compression is never requested, so binary frames are not expected
                        if (l_Result.MessageType != WebSocketMessageType.Text)
                        {
                            l_Stream.SetLength(0);
                            continue;
                        }

                        return Encoding.UTF8.GetString(l_Stream.GetBuffer(), 0, (int)l_Stream.Length);
                    }
                }
            }
        }
    }
}
