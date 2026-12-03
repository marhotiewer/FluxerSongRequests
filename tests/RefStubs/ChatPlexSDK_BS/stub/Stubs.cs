// Stand-ins for the parts of ChatPlexSDK_BS that are too entangled with the game to compile here.
// Only members FluxerSongRequests uses, with the exact signatures of ChatPlexSDK 6.4.x (CP_SDK commit 9c20966).
// The Twitch members FluxerSongRequests touches are the same in BS+ 6.3.3, 6.4.2 and 6.4.5.
// The real interface/base-class sources sit next to this file in ../real, copied unmodified (MIT, HardCPP).
using CP_SDK.Chat.Interfaces;
using System.Collections.Generic;

namespace CP_SDK.Animation
{
    /// Copied from CP_SDK/Animation/AnimationLoader.cs
    public enum EAnimationType
    {
        NONE,
        GIF,
        APNG,
        WEBP,
        AUTODETECT
    }
}

namespace CP_SDK.Chat
{
    /// Same public surface as CP_SDK/Chat/Service.cs for the members FluxerSongRequests calls
    public class Service
    {
        /// Test hook: what RegisterExternalService received
        public static readonly List<IChatService> RegisteredForTests = new List<IChatService>();

        public static void RegisterExternalService(IChatService p_Service)
        {
            RegisteredForTests.Add(p_Service);
        }

        /// Test hook: the multiplexer BeatSaberPlus would have built in Service.Create()
        public static Services.ChatServiceMultiplexer MultiplexerForTests;

        public static Services.ChatServiceMultiplexer Multiplexer => MultiplexerForTests;
    }
}

namespace CP_SDK.Chat.Services
{
    /// Same public surface as CP_SDK/Chat/Services/ChatServiceMultiplexer.cs for the members FluxerSongRequests uses
    public class ChatServiceMultiplexer
    {
        private readonly IList<IChatService> m_Services;

        public ChatServiceMultiplexer(IList<IChatService> p_Services)
        {
            m_Services = p_Services;
        }

        public IReadOnlyList<IChatService> Services => new List<IChatService>(m_Services).AsReadOnly();
    }
}

namespace CP_SDK.Chat.Services.Twitch
{
    /// Same shape as CP_SDK/Chat/Services/Twitch/TwitchHelix.cs (Helix_TokenValidate, the OnTokenValidate event)
    [System.Serializable]
    public class Helix_TokenValidate
    {
        public string       client_id   = "";
        public string       login       = "";
        public List<string> scopes      = new List<string>();
        public string       user_id     = "";
        public int          expires_in  = 0;
    }

    public class TwitchHelix
    {
        public event System.Action<bool, Helix_TokenValidate, string> OnTokenValidate;

        /// Test hook: Twitch answering the token check that TwitchService.Start() triggers
        public void RaiseTokenValidateForTests(bool p_Valid)
            => OnTokenValidate?.Invoke(p_Valid, p_Valid ? new Helix_TokenValidate() : null, p_Valid ? "1" : string.Empty);
    }

    /// Behaves like CP_SDK/Chat/Services/Twitch/TwitchService.cs where FluxerSongRequests touches it:
    /// the constructor subscribes the private HelixAPI_OnTokenValidate, which connects on a valid token
    /// and posts the "token is invalid/expired" system message otherwise.
    public class TwitchService : Services.ChatServiceBase, IChatService
    {
        public string DisplayName { get; } = "Twitch";
        public UnityEngine.Color AccentColor { get; } = new UnityEngine.Color(0.57f, 0.28f, 1f, 0.75f);
        public System.Collections.ObjectModel.ReadOnlyCollection<(IChatService, IChatChannel)> Channels
            => new List<(IChatService, IChatChannel)>().AsReadOnly();

        public TwitchHelix HelixAPI { get; private set; } = null;
        public string OAuthToken => TokenForTests;

        /// Test hooks
        public string TokenForTests = "";
        public bool ConnectedForTests;
        /// Like the real Stop(), which waits for Twitch's background tasks: make one of them post while Stop waits
        public bool PostFromBackgroundOnStopForTests;
        public int  StartCountForTests;
        public int  StopCountForTests;

        public TwitchService()
        {
            HelixAPI = new TwitchHelix();
            HelixAPI.OnTokenValidate += HelixAPI_OnTokenValidate;
        }

        public void Start() { ++StartCountForTests; }
        public void Stop()
        {
            ++StopCountForTests;
            ConnectedForTests = false;

            if (PostFromBackgroundOnStopForTests)
                System.Threading.Tasks.Task.Run(() => m_OnSystemMessageCallbacks?.InvokeAll(this, "background message")).Wait();
        }

        private void HelixAPI_OnTokenValidate(bool p_Valid, Helix_TokenValidate p_Result, string p_TokenUserID)
        {
            if (p_Valid)
                ConnectedForTests = true;
            else
                m_OnSystemMessageCallbacks?.InvokeAll(this, "<color=red><b>Your Twitch token is invalid/expired</b>, please update it to make the chat work!");
        }

        /// Like the real WebPageOnPost -> OnCredentialsUpdated with no Twitch channel set: posts even when not connected
        public void WebPageOnPost(Dictionary<string, string> p_PostData)
            => m_OnSystemMessageCallbacks?.InvokeAll(this, "<b><color=red>No channel configured, messages won't be displayed</color></b>");

        /// Any other system message Twitch can post (missing token permissions...)
        public void SystemMessageForTests(string p_Message)
            => m_OnSystemMessageCallbacks?.InvokeAll(this, p_Message);

        public void RecacheEmotes() { }
        public string WebPageHTMLForm() => string.Empty;
        public string WebPageHTML() => string.Empty;
        public string WebPageJS() => string.Empty;
        public string WebPageJSValidate() => string.Empty;
        public void SendTextMessage(IChatChannel p_Channel, string p_Message) { }
        public bool IsConnectedAndLive() => false;
        public string PrimaryChannelName() => string.Empty;
        public void JoinTempChannel(string p_GroupIdentifier, string p_ChannelName, string p_Prefix, bool p_CanSendMessage) { }
        public void LeaveTempChannel(string p_ChannelName) { }
        public bool IsInTempChannel(string p_ChannelName) => false;
        public void LeaveAllTempChannel(string p_GroupIdentifier) { }
    }
}

namespace CP_SDK
{
    /// Same public surface as CP_SDK/ChatPlexSDK.cs for the member the copied sources use
    public static class ChatPlexSDK
    {
        public static Logging.ILogger Logger { get; set; } = new ConsoleLogger();

        private class ConsoleLogger : Logging.ILogger
        {
            protected override void LogImplementation(ELogType p_Type, string p_Data)              => System.Console.WriteLine($"[CP_SDK {p_Type}] {p_Data}");
            protected override void LogImplementation(ELogType p_Type, System.Exception p_Data)    => System.Console.WriteLine($"[CP_SDK {p_Type}] {p_Data}");
        }
    }
}
