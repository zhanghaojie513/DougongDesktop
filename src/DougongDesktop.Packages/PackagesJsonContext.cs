using System.Text.Json.Serialization;

namespace DougongDesktop.Ui.Core;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(InstalledPluginPackage))]
[JsonSerializable(typeof(MarketplaceIndexDocument))]
internal sealed partial class PackagesJsonContext : JsonSerializerContext;
