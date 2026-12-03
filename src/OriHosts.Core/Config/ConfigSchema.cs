using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace OriHosts.Config;

/// <summary>The JSON schemas of the two config files, made from the classes that read them so they cannot drift.</summary>
public static class ConfigSchema
{
    public const string RepoFileName = "orihosts.schema.json";
    public const string UserFileName = "orihosts.user.schema.json";

    private static readonly JsonSerializerOptions Indented = new() {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSchemaExporterOptions Options = new() {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = (context, node) => {
            if (node is not JsonObject schema) {
                return node;
            }

            object[]? attributes =
                context.PropertyInfo?.AttributeProvider?.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false) ??
                (context.PropertyInfo is null ?
                    context.TypeInfo.Type.GetCustomAttributes(typeof(DescriptionAttribute), inherit: false) :
                    null);
            if (attributes is [DescriptionAttribute description, ..]) {
                schema.Insert(0, "description", description.Description);
            }

            return schema;
        },
    };

    public static string Repo() => Export(ConfigJsonContext.Default.RepoConfig, "orihosts.json");

    public static string User() => Export(ConfigJsonContext.Default.UserConfig, "orihosts user config");

    private static string Export(System.Text.Json.Serialization.Metadata.JsonTypeInfo type, string title)
    {
        var schema = (JsonObject)JsonSchemaExporter.GetJsonSchemaAsNode(type, Options);
        schema.Insert(0, "$schema", "https://json-schema.org/draft/2020-12/schema");
        schema.Insert(1, "title", title);
        return schema.ToJsonString(Indented).ReplaceLineEndings("\n") + "\n";
    }
}
