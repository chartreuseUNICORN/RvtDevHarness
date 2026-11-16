// H1 LIVE-VERIFICATION FIXTURE - benign preview SNIPPET (dry run, always rolled back).
// Row: H1-F3. Gives the options bar a real change set to Accept: moves ONE existing wall 1 ft along X.
// Accept replays it for real, so use it only on the throwaway model. Needs at least one wall in the model.
// Do not `return` here: the --transaction wrapper emits this body before the commit.
// Guide: docs\h1-verification-fixtures.md; plan: Step 3 row 6.
// Use: rvtharness preview --file <this file> --transaction h1-f3 --label h1-f3
var wall = new FilteredElementCollector(doc).OfClass(typeof(Wall)).WhereElementIsNotElementType().FirstElement();
if (wall != null)
{
    ElementTransformUtils.MoveElement(doc, wall.Id, new XYZ(1.0, 0.0, 0.0));
}
