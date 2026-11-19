# DirectContext3D (transient overlay graphics)

Evidence tags: see SKILL.md §4. All live observations here are Revit 2024 only.

- Recipe that renders a coloured translucent surface (the same one RevitLookup uses):
  a `VertexFormatBits.Position` buffer (`GetVertexStreamPosition`, `VertexPosition(XYZ)`), an
  `EffectInstance(VertexFormatBits.Position)` with `SetColor(Color)` then `SetTransparency(double)`,
  flushed with `PrimitiveType.TriangleList` in the transparent pass
  (`DrawContext.IsTransparentPass()`) when transparency > 0, in the opaque pass when it is 0.
  `[live 2024]`
- Two recipes that look right and are wrong: vertex colours on
  `VertexFormatBits.PositionNormalColored` (`ColorWithTransparency` per vertex) render flat GREY and
  opaque; calling `EffectInstance.SetColor`/`SetTransparency` on an effect built for a `*Colored`
  format renders BLACK and near-opaque. `[live 2024]`
- Ranges: `EffectInstance.SetTransparency` is 0..1 with 0 = opaque. `ColorWithTransparency`'s fourth
  argument is TRANSPARENCY 0..255 (0 = opaque), not alpha. `[live 2024]`
- Revit still calls `RenderScene` for the opaque pass when `UseInTransparentPass` is true. Draw the
  translucent surface in the transparent pass and crisp edges (`IndexLine`/`GetIndexStreamLine`,
  `PrimitiveType.LineList`, its own effect with `SetColor` only) in the opaque pass. Edge indices are
  16-bit: chunk below 65 536 vertices. `[live 2024]`
- Register with
  `ExternalServiceRegistry.GetService(ExternalServices.BuiltInExternalServices.DirectContext3DService)`
  as `MultiServerService`, `AddServer`, then `SetActiveServers(IList<Guid>)`; there is no
  `AddActiveServer`. Register once at startup, wrapped so a failure degrades to "no overlay".
  `[live 2024]`
- Return false from `UsesHandles` (handles persist external geometry as document elements). Create
  vertex and index buffers inside `RenderScene`, never on a request thread. Return a union bounding
  box from `GetBoundingBox` so culling and zoom-to-fit work. `[code]` UNVERIFIED: that returning
  `null` from `GetBoundingBox` means "no bounds", and whether `Document.ExportImage` includes
  DirectContext3D geometry.
- Plan views, open question: one record says gating `CanExecute` on `view is View3D` was NOT observed
  to stop drawing in plan views and needs re-verification; another records the plan view as "good"
  with no detail. Treat it as unsettled (UNVERIFIED either way); re-verify with the human before
  relying on either.
- A server registered from hot-loaded code pins its load context; keep the server and its buffers in
  the startup (manifest-loaded) add-in. Drive anything judged on screen (colours, transparency) from
  a file the server re-reads, so a visual hypothesis costs seconds, not a Revit restart.
- Observed 2026-11-18 (Revit 2024): in a session where an add-in registers a DirectContext3D server,
  an exception thrown by other code AFTER it changed the model can surface as
  `SEHException (0x80004005): External component has thrown an exception.` with
  `Autodesk.Revit.Proxy.DB.DirectContext3D.IDirectContext3DServerBridge.getBoundingBox_` in the stack,
  hiding the real exception. The same exception thrown before any model change comes back as the managed
  exception. Root cause not established. The frame does not mean the server is broken; find the real
  error by running the steps one at a time, each in its own try/catch.
