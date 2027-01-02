using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Niobium.Identity.API.Server;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class ReleaseMarkerTests
{
    [TestMethod]
    public void Opaque_release_header_only_accepts_exact_packaged_marker()
    {
        string marker = new('a', 64);
        var context = new DefaultHttpContext();
        ReleaseMarker.Apply(context.Response, marker);
        Assert.AreEqual(marker, context.Response.Headers[ReleaseMarker.Header].ToString());
        foreach (string? invalid in new[] { null, "", marker.ToUpperInvariant(), marker + "\n", marker[..63], new string('g', 64) })
        {
            var missing = new DefaultHttpContext();
            missing.Response.Headers[ReleaseMarker.Header] = "invented";
            ReleaseMarker.Apply(missing.Response, invalid);
            Assert.IsFalse(missing.Response.Headers.ContainsKey(ReleaseMarker.Header));
        }
    }

    [TestMethod]
    public void Packaged_marker_read_is_fixed_length_and_fail_closed()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(directory, "identity-release.marker");
            Assert.IsNull(ReleaseMarker.Read(path));
            string marker = new('b', 64);
            File.WriteAllText(path, marker);
            Assert.AreEqual(marker, ReleaseMarker.Read(path));
            File.WriteAllText(path, marker + "\n");
            Assert.IsNull(ReleaseMarker.Read(path));
            File.WriteAllBytes(path, Enumerable.Repeat((byte)0xff, 64).ToArray());
            Assert.IsNull(ReleaseMarker.Read(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
