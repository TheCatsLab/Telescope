using Cats.Telescope.VsExtension.Core.Enums;

namespace Cats.Telescope.VsExtension.Core.Utils;

/// <summary>
/// Maps the ARM site <c>kind</c> envelope field to a tree node type.
/// Kind is a top-level resource property (for example <c>functionapp,linux</c>),
/// not a value inside the site properties JSON.
/// </summary>
internal static class WebSiteKindClassifier
{
    /// <summary>
    /// Returns <see cref="ResourceNodeType.Function"/> when <paramref name="kind"/>
    /// contains <c>functionapp</c> (any casing, including linux/container variants);
    /// otherwise <see cref="ResourceNodeType.WebService"/>.
    /// </summary>
    public static ResourceNodeType Classify(string kind)
    {
        if (!string.IsNullOrEmpty(kind)
            && kind.IndexOf("functionapp", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return ResourceNodeType.Function;
        }

        return ResourceNodeType.WebService;
    }
}
