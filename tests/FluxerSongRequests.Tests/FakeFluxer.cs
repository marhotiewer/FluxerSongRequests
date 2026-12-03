using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace FluxerSongRequests.Tests
{
    /// <summary>
    /// A scriptable stand-in for a Fluxer instance: GET /v1/gateway/bot, POST /v1/channels/{id}/messages and the gateway WebSocket.
    /// The test drives it step by step: wait for what the client sends, then answer.
    /// </summary>
    internal sealed class FakeFluxer : IAsyncDisposable
    {
        internal sealed class Post
        {
            public string   ChannelId;
            public string   Authorization;
            public JObject  Body;
            public DateTime At;
        }

        private WebApplication m_App;

        internal string BaseUrl { get; private set; }
        internal int    GatewayBotCalls;
        internal string LastGatewayBotAuthorization;
        /// <summary>Status code for GET /v1/gateway/bot, 200 = answer normally</summary>
        internal volatile int GatewayBotStatus = 200;
        internal string LastGatewayQuery;

        /// <summary>Each accepted gateway socket</summary>
        internal readonly Channel<GatewayConnection>    Connections = Channel.CreateUnbounded<GatewayConnection>();
        internal readonly Channel<Post>                 Posts       = Channel.CreateUnbounded<Post>();
        /// <summary>Status codes to answer the next message POSTs with (then 200)</summary>
        internal readonly ConcurrentQueue<(int Status, string Body)> NextPostResponses = new ConcurrentQueue<(int, string)>();

        internal async Task StartAsync()
        {
            var l_Builder = WebApplication.CreateBuilder();
            l_Builder.Logging.ClearProviders();
            l_Builder.WebHost.UseUrls("http://127.0.0.1:0");

            m_App = l_Builder.Build();
            m_App.UseWebSockets();

            m_App.MapGet("/v1/gateway/bot", (HttpContext p_Context) =>
            {
                Interlocked.Increment(ref GatewayBotCalls);
                LastGatewayBotAuthorization = p_Context.Request.Headers.Authorization.ToString();
                if (GatewayBotStatus != 200)
                    return Results.StatusCode(GatewayBotStatus);
                return Results.Text(new JObject { ["url"] = BaseUrl.Replace("http://", "ws://") + "/gw", ["shards"] = 1 }.ToString(), "application/json");
            });

            m_App.MapPost("/v1/channels/{id}/messages", async (HttpContext p_Context, string id) =>
            {
                using var l_Reader = new StreamReader(p_Context.Request.Body);
                var l_Body = JObject.Parse(await l_Reader.ReadToEndAsync());
                await Posts.Writer.WriteAsync(new Post
                {
                    ChannelId       = id,
                    Authorization   = p_Context.Request.Headers.Authorization.ToString(),
                    Body            = l_Body,
                    At              = DateTime.UtcNow
                });

                if (NextPostResponses.TryDequeue(out var l_Next))
                    return Results.Text(l_Next.Body, "application/json", Encoding.UTF8, l_Next.Status);

                return Results.Text(new JObject { ["id"] = "5000", ["content"] = l_Body["content"] }.ToString(), "application/json");
            });

            m_App.Map("/gw", async (HttpContext p_Context) =>
            {
                if (!p_Context.WebSockets.IsWebSocketRequest)
                {
                    p_Context.Response.StatusCode = 400;
                    return;
                }

                LastGatewayQuery = p_Context.Request.QueryString.Value;
                var l_Socket        = await p_Context.WebSockets.AcceptWebSocketAsync();
                var l_Connection    = new GatewayConnection(l_Socket);
                await Connections.Writer.WriteAsync(l_Connection);
                await l_Connection.RunAsync();
            });

            await m_App.StartAsync();
            BaseUrl = m_App.Urls.GetEnumerator() is var l_Enum && l_Enum.MoveNext() ? l_Enum.Current : throw new Exception("no url");
        }

        public async ValueTask DisposeAsync()
        {
            if (m_App != null)
                await m_App.DisposeAsync();
        }
    }

    /// <summary>
    /// One gateway socket, seen from the server side
    /// </summary>
    internal sealed class GatewayConnection
    {
        private readonly WebSocket                  m_Socket;
        private readonly SemaphoreSlim              m_SendLock  = new SemaphoreSlim(1, 1);
        private readonly TaskCompletionSource<bool> m_Done      = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        internal readonly Channel<JObject> Received = Channel.CreateUnbounded<JObject>();
        /// <summary>Answer heartbeats with ACKs (turn off to simulate a zombie connection)</summary>
        internal volatile bool AutoAckHeartbeats = true;
        internal int HeartbeatCount;
        internal WebSocketCloseStatus? ClientCloseStatus;
        internal bool Closed => m_Done.Task.IsCompleted;

        internal GatewayConnection(WebSocket p_Socket) { m_Socket = p_Socket; }

        internal async Task RunAsync()
        {
            var l_Buffer = new byte[64 * 1024];
            try
            {
                while (m_Socket.State == WebSocketState.Open || m_Socket.State == WebSocketState.CloseSent)
                {
                    using var l_Stream = new MemoryStream();
                    WebSocketReceiveResult l_Result;
                    do
                    {
                        l_Result = await m_Socket.ReceiveAsync(l_Buffer, CancellationToken.None);
                        l_Stream.Write(l_Buffer, 0, l_Result.Count);
                    } while (!l_Result.EndOfMessage);

                    if (l_Result.MessageType == WebSocketMessageType.Close)
                    {
                        ClientCloseStatus = l_Result.CloseStatus;
                        if (m_Socket.State == WebSocketState.CloseReceived)
                            await m_Socket.CloseOutputAsync(l_Result.CloseStatus ?? WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
                        break;
                    }

                    var l_Payload = JObject.Parse(Encoding.UTF8.GetString(l_Stream.ToArray()));
                    if (l_Payload.Value<int>("op") == 1)
                    {
                        Interlocked.Increment(ref HeartbeatCount);
                        if (AutoAckHeartbeats)
                            await SendAsync(new JObject { ["op"] = 11 });
                    }

                    await Received.Writer.WriteAsync(l_Payload);
                }
            }
            catch (Exception)
            {
                /// Client aborted
            }
            finally
            {
                Received.Writer.TryComplete();
                m_Done.TrySetResult(true);
            }
        }

        internal async Task SendAsync(JObject p_Payload)
        {
            var l_Bytes = Encoding.UTF8.GetBytes(p_Payload.ToString(Newtonsoft.Json.Formatting.None));
            await m_SendLock.WaitAsync();
            try { await m_Socket.SendAsync(l_Bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
            finally { m_SendLock.Release(); }
        }

        internal Task DispatchAsync(string p_Type, int p_Seq, JToken p_Data)
            => SendAsync(new JObject { ["op"] = 0, ["t"] = p_Type, ["s"] = p_Seq, ["d"] = p_Data });

        /// <summary>Next non-heartbeat payload the client sent</summary>
        internal async Task<JObject> NextAsync(int p_TimeoutMs = 5000)
        {
            using var l_CTS = new CancellationTokenSource(p_TimeoutMs);
            while (true)
            {
                var l_Payload = await Received.Reader.ReadAsync(l_CTS.Token);
                if (l_Payload.Value<int>("op") != 1)
                    return l_Payload;
            }
        }

        internal async Task CloseAsync(int p_Code, string p_Reason)
        {
            try
            {
                await m_Socket.CloseOutputAsync((WebSocketCloseStatus)p_Code, p_Reason, CancellationToken.None);
            }
            catch { }
            await WaitClosedAsync();
        }

        internal Task WaitClosedAsync(int p_TimeoutMs = 5000)
            => Task.WhenAny(m_Done.Task, Task.Delay(p_TimeoutMs));
    }
}
