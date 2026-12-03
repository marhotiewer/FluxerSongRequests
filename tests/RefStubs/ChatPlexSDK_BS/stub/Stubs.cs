// Stand-ins for the parts of ChatPlexSDK_BS that are too entangled with the game to compile here.
// Only members FluxerSongRequests uses, with the exact signatures of ChatPlexSDK 6.4.x (CP_SDK commit 9c20966).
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
