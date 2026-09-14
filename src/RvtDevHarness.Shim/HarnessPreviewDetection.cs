using System;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Duck-typed detection of the preview marker a hot-loaded assembly declares for itself (design
    /// §12: an impl may reference only the Revit API + BCL, so the marker cannot be a shared interface
    /// or a shared attribute type — the CLI-generated snippet assembly declares its own attribute type
    /// named <see cref="AttributeFullName"/>, and this checks the name only).
    ///
    /// A type marked this way is ALWAYS run inside a rolled-back TransactionGroup (the kernel's
    /// PreviewSandbox) or later replayed only by the human ribbon Accept; it is refused on the ordinary
    /// run/query/eval invoke path regardless of the transaction gate's state.
    ///
    /// The check reads <see cref="Type.GetCustomAttributesData"/> — reflection-only metadata — and never
    /// <c>GetCustomAttributes()</c>: the latter would construct an attribute instance from the untrusted
    /// hot-loaded assembly, running its constructor before any decision has been made.
    ///
    /// Only the type's OWN attribute data is inspected: attribute inheritance from a base type is not
    /// honoured, so a preview marker cannot be acquired implicitly. Revit-free.
    /// </summary>
    public static class HarnessPreviewDetection
    {
        /// <summary>The full name of the marker attribute a hot-loaded assembly declares for itself.</summary>
        public const string AttributeFullName = "RvtDevHarness.HarnessPreviewAttribute";

        /// <summary>
        /// True when <paramref name="type"/> declares the preview marker attribute. Never throws:
        /// any failure to read metadata is treated as "not a preview" (fail closed).
        /// </summary>
        public static bool IsPreviewType(Type type)
        {
            if (type == null)
            {
                return false;
            }

            try
            {
                foreach (var data in type.GetCustomAttributesData())
                {
                    var attributeType = data.AttributeType;
                    if (attributeType != null
                        && string.Equals(attributeType.FullName, AttributeFullName, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
            catch
            {
                // Unreadable metadata must never grant the exemption.
                return false;
            }

            return false;
        }
    }
}
