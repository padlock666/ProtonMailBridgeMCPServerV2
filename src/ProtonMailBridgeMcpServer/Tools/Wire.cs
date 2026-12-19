using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using ModelContextProtocol.Protocol;

namespace ProtonMailBridgeMcpServer;

internal static class Wire
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    internal static JsonElement Schema<T>(bool output)
    {
        var schema = Json.GetJsonSchemaAsNode(typeof(T), new()
        {
            TreatNullObliviousAsNonNullable = true
        }).AsObject();
        var properties = schema["properties"]!.AsObject();
        if (output)
        {
            // ThreadItem inherits summary fields through a copy constructor, which
            // the schema exporter cannot infer as required constructor parameters.
            if (typeof(T) == typeof(ThreadResult))
            {
                var summary = Json.GetJsonSchemaAsNode(typeof(Summary));
                properties["items"]!["items"]!["required"] = summary["required"]!.DeepClone();
            }
            if (typeof(T) == typeof(MailboxesResult))
                properties["mailboxes"]!["items"]!["properties"]!["type"]!["enum"] =
                    new JsonArray("system", "folder", "label", "container");
            if (typeof(T) == typeof(EmailResult))
                properties["format"]!["enum"] = new JsonArray("text", "html");
            properties["content_trust"] = new JsonObject { ["type"] = "string", ["const"] = "untrusted" };
            (schema["required"] ??= new JsonArray()).AsArray().Add("content_trust");
        }
        else
        {
            foreach (var (key, node) in properties)
            {
                var field = node!.AsObject();
                if (field["type"] is JsonArray types && key != "cursor")
                {
                    field["type"] = types.First(t => t!.GetValue<string>() != "null")!.GetValue<string>();
                    field.Remove("default");
                }
                switch (key)
                {
                    case "format": field["enum"] = new JsonArray("text", "html"); break;
                    case "headers":
                        field["minItems"] = 1;
                        field["items"] = new JsonObject { ["type"] = "string", ["pattern"] = "^[!-9;-~]+$" };
                        break;
                    case "limit":
                        field["minimum"] = 1;
                        field["description"] = "Page size, normally 20 and at most 100. Limits are configurable.";
                        break;
                    case "max_characters":
                        field["minimum"] = 1;
                        field["maximum"] = 100000;
                        break;
                    case "min_size" or "max_size" or "offset": field["minimum"] = 0; break;
                    case "since": field["description"] = "Inclusive first IMAP internal date (YYYY-MM-DD)."; break;
                    case "before": field["description"] = "Exclusive end date (YYYY-MM-DD)."; break;
                    case "cursor": field["description"] = "Reuse the previous next_cursor with unchanged arguments."; break;
                    case "query": field["description"] = "Case-insensitive substring in decoded subject or body."; break;
                }
                if (field["type"]?.ToString() == "string")
                    field["minLength"] = 1;
            }
        }
        return JsonSerializer.SerializeToElement(schema);
    }

    internal static T Read<T>(JsonElement args)
    {
        foreach (var field in args.EnumerateObject())
        {
            if ((field.Value.ValueKind == JsonValueKind.Null && field.Name != "cursor") ||
                (field.Value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(field.Value.GetString())))
                throw new MailException("invalid_arguments");
        }
        var request = args.Deserialize<T>(Json) ?? throw new MailException("invalid_arguments");
        if (request is ListRequest { Limit: <= 0 } or SearchRequest { Limit: <= 0 } or ThreadRequest { Limit: <= 0 })
            throw new MailException("invalid_arguments");
        if (request is HeadersRequest headers)
            ContentService.Validate(headers);
        if (request is EmailRequest email)
            ContentService.Validate(email);
        if (request is SearchRequest search)
            SearchService.Validate(search);
        return request;
    }

    internal static CallToolResult Success<T>(T result)
    {
        var payload = JsonSerializer.SerializeToNode(result, Json)!.AsObject();
        payload.Add("content_trust", "untrusted");
        var element = JsonSerializer.SerializeToElement(payload);
        return new()
        {
            StructuredContent = element,
            Content = [new TextContentBlock { Text = element.GetRawText() }]
        };
    }

    internal static CallToolResult Error(MailException error) => new()
    {
        IsError = true,
        Content = [new TextContentBlock
        {
            Text = JsonSerializer.Serialize(new { error.Code, error.Message, error.Retryable }, Json)
        }]
    };
}
