using ModelContextProtocol;

namespace Aqtf.Mcp;

/// <summary>
/// A tool argument problem. Deriving from <see cref="McpException"/> makes the SDK return the message to the model
/// as an <c>isError</c> tool result it can act on (other exception types are reported with a generic message).
/// </summary>
public sealed class ToolInputException(string message) : McpException(message);
