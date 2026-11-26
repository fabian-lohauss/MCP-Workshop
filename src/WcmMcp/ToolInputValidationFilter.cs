using System.Runtime.CompilerServices;
using System.Text.Json;
using Json.Schema;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WcmMcp;

public static class ToolInputValidationExtensions
{
    public static IMcpServerBuilder WithToolInputValidation(this IMcpServerBuilder builder)
    {
        var filter = new ToolInputValidationFilter();
        return builder.WithRequestFilters(filters => filters.AddCallToolFilter(filter.Filter));
    }
}

internal sealed class ToolInputValidationFilter
{
    private readonly ConditionalWeakTable<McpServerTool, JsonSchema> schemas = new();

    public McpRequestFilter<CallToolRequestParams, CallToolResult> Filter => next => async (context, cancellationToken) =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.MatchedPrimitive is not McpServerTool tool)
        {
            return await next(context, cancellationToken);
        }

        var schema = schemas.GetValue(tool, static tool => JsonSchema.Build(
            tool.ProtocolTool.InputSchema,
            new BuildOptions { Dialect = Dialect.Draft202012, SchemaRegistry = new() }));
        var arguments = context.Params.Arguments is { } supplied
            ? JsonSerializer.SerializeToElement(supplied)
            : JsonSerializer.SerializeToElement(new Dictionary<string, JsonElement>());
        var result = schema.Evaluate(arguments, new EvaluationOptions { OutputFormat = OutputFormat.List });
        if (result.IsValid)
        {
            return await next(context, cancellationToken);
        }

        // Instance paths and validator messages can contain secrets, including dictionary keys.
        var failures = (result.Details ?? []).Prepend(result)
            .Where(detail => !detail.IsValid && detail.Errors is { Count: > 0 })
            .SelectMany(detail => detail.Errors!.Keys.Select(keyword =>
                $"Schema '{detail.EvaluationPath}' failed '{keyword}'."))
            .Distinct(StringComparer.Ordinal);
        return new CallToolResult
        {
            IsError = true,
            Content = [new TextContentBlock
            {
                Text = "Tool arguments do not match the input schema. "
                    + string.Join(" ", failures)
                    + " Check the tool's input schema in tools/list."
            }]
        };
    };
}
