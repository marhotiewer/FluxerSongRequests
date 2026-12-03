using CP_SDK.Chat.Interfaces;

namespace FluxerSongRequests.Models
{
    /// <summary>
    /// A Fluxer guild text channel that BeatSaberPlus can read from and reply to
    /// </summary>
    public class FluxerChannel : IChatChannel
    {
        public string   Id              { get; internal set; }
        public string   Name            { get; internal set; }
        public string   GuildId         { get; internal set; }
        public string   GuildName       { get; internal set; }
        public bool     IsTemp          => false;
        public string   Prefix          => string.Empty;
        public bool     CanSendMessages { get; internal set; } = true;
        public bool     Live            => false;
        public int      ViewerCount     => 0;
    }

    /// <summary>
    /// The author of a Fluxer message
    /// </summary>
    public class FluxerUser : IChatUser
    {
        private static readonly IChatBadge[] s_NoBadges = new IChatBadge[0];

        public string       Id              { get; internal set; }
        public string       UserName        { get; internal set; }
        public string       DisplayName     { get; internal set; }
        public string       PaintedName     { get; internal set; }
        public string       Color           { get; internal set; }
        public bool         IsBroadcaster   { get; internal set; }
        public bool         IsModerator     { get; internal set; }
        public bool         IsSubscriber    => false;
        public bool         IsVip           => false;
        public IChatBadge[] Badges          => s_NoBadges;
    }

    /// <summary>
    /// A Fluxer chat message
    /// </summary>
    public class FluxerMessage : IChatMessage
    {
        private static readonly IChatEmote[] s_NoEmotes = new IChatEmote[0];

        public string       Id              { get; internal set; }
        public bool         IsSystemMessage => false;
        public bool         IsActionMessage => false;
        public bool         IsHighlighted   => false;
        public bool         IsGiganticEmote => false;
        public bool         IsPing          { get; internal set; }
        public string       Message         { get; internal set; }
        public IChatUser    Sender          { get; internal set; }
        public IChatChannel Channel         { get; internal set; }
        public IChatEmote[] Emotes          => s_NoEmotes;
    }
}
