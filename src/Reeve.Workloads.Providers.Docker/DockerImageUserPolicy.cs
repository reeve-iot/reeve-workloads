using System;
using System.Globalization;

namespace Reeve.Workloads.Providers.Docker;

/// <summary>Decides the user a container without consent to run as root is created with, from the image's
/// <c>Config.User</c>. Mirrors Kubernetes <c>runAsNonRoot</c>: a numeric non-zero UID is kept, a named user is
/// refused. Unlike Kubernetes, an image that runs as root (no USER, <c>0</c> or <c>root</c>) is not refused but
/// started as <see cref="DockerPrivilegeRenderer.NonRootFallbackUser"/>.</summary>
internal static class DockerImageUserPolicy
{
    internal readonly record struct Decision(string? User);

    public static Decision Decide(string? imageUser)
    {
        var trimmed = imageUser?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return new(DockerPrivilegeRenderer.NonRootFallbackUser);
        }

        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        var userPart = colon < 0 ? trimmed : trimmed[..colon];

        if (string.Equals(userPart, "root", StringComparison.Ordinal))
        {
            return new(DockerPrivilegeRenderer.NonRootFallbackUser);
        }

        if (userPart.Length > 0
            && long.TryParse(userPart, NumberStyles.None, CultureInfo.InvariantCulture, out var uid))
        {
            return uid == 0 ? new(DockerPrivilegeRenderer.NonRootFallbackUser) : new(trimmed);
        }

        return new(null);
    }
}
