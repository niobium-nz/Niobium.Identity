using System.Text;
using Microsoft.AspNetCore.Http;

namespace Niobium.Identity.API.Server;

/// <summary>Opaque packaged build identity, never an authentication input.</summary>
internal static class ReleaseMarker
{
    internal const string Header = "X-Niobium-Release";
    private static readonly string? Value = Read(Path.Combine(AppContext.BaseDirectory, "identity-release.marker"));

    internal static string? Read(string path)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length != 64)
                return null;
            Span<byte> bytes = stackalloc byte[64];
            file.ReadExactly(bytes);
            if (file.ReadByte() != -1)
                return null;
            string value = Encoding.ASCII.GetString(bytes);
            return Valid(value) ? value : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Valid(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static void Apply(HttpResponse response) => Apply(response, Value);

    internal static void Apply(HttpResponse response, string? value)
    {
        response.Headers.Remove(Header);
        if (Valid(value))
            response.Headers[Header] = value;
    }
}
