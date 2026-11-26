using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace HelloMcp;

[McpServerToolType]
public sealed class HelloTools
{
    [McpServerTool(Name = "hello", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Greet a person. Returns a tool error if the name is blank.")]
    public string Hello(
        [Description("A nonblank name of the person to greet.")] string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new McpException("A nonblank name is required.");
        }

        return $"Hello, {name}!";
    }
}
