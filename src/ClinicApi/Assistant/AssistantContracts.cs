namespace ClinicApi.Assistant;

public sealed record AssistantRequest(string? Message);

public sealed record AssistantResponse(string Reply, bool Fallback = false);
