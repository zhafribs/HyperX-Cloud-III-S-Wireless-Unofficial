using System.Globalization;
using System.Text.Json;
using Ungenuity.Audio.Linux;
using Ungenuity.Core.Models;

namespace Ungenuity.Audio.Linux;

/// <summary>
/// A single PipeWire/PulseAudio endpoint as reported by <c>pactl -f json list sinks|sources</c>.
/// </summary>
public sealed record PipeWireEndpoint(
    string Name,
    string Description,
    bool IsDefault,
    bool IsMuted,
    float VolumeScalar,
    bool IsMonitor);

/// <summary>
/// Parses and matches PipeWire endpoint JSON emitted by pactl.
/// </summary>
public static class PipeWireEndpointParser
{
    public static IReadOnlyList<PipeWireEndpoint> Parse(string json, bool isCapture, string? defaultEndpointName = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var endpoints = new List<PipeWireEndpoint>();
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                string name = ReadString(item, "name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string description = ReadString(item, "description");
                bool mute = ReadBool(item, "mute");
                float volume = ReadVolumeScalar(item);

                bool isMonitor = name.EndsWith(".monitor", StringComparison.OrdinalIgnoreCase) ||
                    description.StartsWith("Monitor of ", StringComparison.OrdinalIgnoreCase);

                // Monitor sources are not real microphones and cannot be selected as a capture endpoint.
                if (isCapture && isMonitor)
                {
                    continue;
                }

                endpoints.Add(new PipeWireEndpoint(
                    Name: name,
                    Description: string.IsNullOrWhiteSpace(description) ? name : description,
                    IsDefault: string.Equals(name, defaultEndpointName, StringComparison.OrdinalIgnoreCase),
                    IsMuted: mute,
                    VolumeScalar: Math.Clamp(volume, 0.0f, 1.0f),
                    IsMonitor: isMonitor));
            }

            return endpoints;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static PipeWireEndpoint? FindHeadsetEndpoint(
        IReadOnlyList<PipeWireEndpoint> endpoints,
        string endpointNameToken,
        bool isCapture)
    {
        if (endpoints.Count == 0 || string.IsNullOrWhiteSpace(endpointNameToken))
        {
            return null;
        }

        string token = endpointNameToken.Trim();
        string normalizedNameToken = token.Replace(' ', '_');
        string? tokenWithoutWireless = token.Replace(" Wireless", string.Empty, StringComparison.OrdinalIgnoreCase);

        return endpoints
            .Where(e => !e.IsMonitor)
            .Where(e => e.Name.StartsWith("effect_input.hyprx_", StringComparison.OrdinalIgnoreCase) is false)
            .Where(e => e.Name.StartsWith("hyprx_", StringComparison.OrdinalIgnoreCase) is false)
            .Where(e =>
                e.Description.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                e.Name.Contains(normalizedNameToken, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(tokenWithoutWireless) &&
                 e.Description.Contains(tokenWithoutWireless, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(e =>
                e.Name.Contains(normalizedNameToken, StringComparison.OrdinalIgnoreCase) &&
                e.Description.Contains(token, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(e => e.IsDefault)
            .FirstOrDefault();
    }

    private static string ReadString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value) || value.ValueKind != JsonValueKind.String)
        {
            return string.Empty;
        }

        return value.GetString() ?? string.Empty;
    }

    private static bool ReadBool(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out JsonElement value))
        {
            return false;
        }

        return value.ValueKind == JsonValueKind.True;
    }

    private static float ReadVolumeScalar(JsonElement element)
    {
        if (!element.TryGetProperty("volume", out JsonElement volume) || volume.ValueKind != JsonValueKind.Object)
        {
            return 1.0f;
        }

        foreach (JsonProperty channel in volume.EnumerateObject())
        {
            if (channel.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (channel.Value.TryGetProperty("value_percent", out JsonElement percentElement) &&
                percentElement.ValueKind == JsonValueKind.String)
            {
                string raw = (percentElement.GetString() ?? string.Empty).Trim().TrimEnd('%');
                if (float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float percent))
                {
                    return percent / 100.0f;
                }
            }
        }

        return 1.0f;
    }
}
