namespace OrbBot.Core.Ports;

/// <summary>Whether a broker session can be used today. The daily login itself is always a manual 2FA step.</summary>
public abstract record SessionStatus;

/// <summary>The session is logged in and usable.</summary>
public sealed record SessionReady : SessionStatus;

/// <summary>The owner must log in; the link starts the broker's own login page.</summary>
/// <param name="LoginUrl">Where to log in.</param>
public sealed record SessionNeedsLogin(Uri LoginUrl) : SessionStatus;

/// <summary>The session state could not be determined or the broker reported a fault.</summary>
/// <param name="Message">What went wrong, for the alert.</param>
public sealed record SessionError(string Message) : SessionStatus;
