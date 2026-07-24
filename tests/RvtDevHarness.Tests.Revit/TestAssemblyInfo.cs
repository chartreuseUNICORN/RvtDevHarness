using System.Reflection;

// ricaun.RevitTest reads this assembly metadata to decide which Revit version runs the test
// assembly (see .claude/skills/revit-test, "TestAdapter configuration"). One attribute,
// assembly-wide — keep it ONLY in this file and nothing else here.
// NOTE (skill trap): AssemblyMetadata is AllowMultiple, so a duplicate "NUnit.Version" would
// build SILENTLY and leave which-Revit-opens ambiguous. This is the single source of truth.
[assembly: AssemblyMetadata("NUnit.Version", "2024")]
