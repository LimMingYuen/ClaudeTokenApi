using Microsoft.AspNetCore.SignalR;

namespace ClaudeTokenTracker.Api.Hubs;

/// <summary>The hub that sends "usageUpdated" with the count of new rows to the browser.</summary>
public class UsageHub : Hub;
