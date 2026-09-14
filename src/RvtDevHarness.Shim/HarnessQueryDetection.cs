using System;

namespace RvtDevHarness.Shim
{
    /// <summary>
    /// Duck-typed detection of the read-only marker a hot-loaded assembly declares for itself
    /// (design §12: an impl may reference only the Revit API + BCL, so read-only intent cannot be a
    /// shared interface or a shared attribute type). A type is treated as a query when it carries an
    /// attribute whose full name is <see cref="AttributeFullName"/>, matched by name only.
    ///
    /// The check reads <see cref="Type.GetCustomAttributesData"/> — reflection-only metadata — and never
    /// <c>GetCustomAttributes()</c>: the latter would construct an attribute instance from the untrusted
    /// hot-loaded assembly, running its constructor before the gate has made any decision.
    ///
    /// Only the type's OWN attribute data is inspected: attribute inheritance from a base type is not
    /// honoured, so a query marker cannot be acquired implicitly. Revit-free.
    /// </summary>
    public static class HarnessQueryDetection
    {
        /// <summary>The full name of the marker attribute a hot-loaded assembly declares for itself.</summary>
        public const string AttributeFullName = "RvtDevHarness.HarnessQueryAttribute";

        /// <summary>
        /// True when <paramref name="type"/> declares the read-only marker attribute. Never throws:
        /// any failure to read metadata is treated as "not a query" (fail closed).
        /// </summary>
        public static bool IsQueryType(Type type)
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
