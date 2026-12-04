using Microsoft.AspNetCore.SignalR;

namespace ClaudeTokenTracker.Api.Hubs;

/// <summary>Server -> browser only: sends "usageUpdated" (count of new rows) after each ingest.</summary>
public class UsageHub : Hub;
