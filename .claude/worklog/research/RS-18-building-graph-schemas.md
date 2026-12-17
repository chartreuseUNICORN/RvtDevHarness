# RS-18: Reference schemas and ontologies for a building-model knowledge graph, and BIM-to-graph prior art

**Fact Sheet** | IFC 4.3 / ifcOWL / BOT+LBD / Brick / ASHRAE 223P / REC / Autodesk AEC Data Model / Speckle / Revit-to-graph projects | **Date:** 2026-12-03

## Questions Addressed

- PART A (candidate schemas), one section each: A1 IFC 4.3 relationship model and IFC 5 state. A2 ifcOWL. A3 BOT and the LBD stack (OPM/PROPS, FSO, BEO/MEP). A4 Brick. A5 ASHRAE 223P. A6 RealEstateCore. A7 Autodesk AEC Data Model API. A8 Speckle object model. A9 Revit-native property-graph schemas (named projects).
- For each: version and date, governing body and licence, fit against our coverage list (links/federation, MEP connectivity, hosting, spatial containment, type/instance, properties), weaknesses, RDF vs property graph, mappings to the others, adoption evidence.
- PART B (prior art): B1 IFC/Revit-to-graph tools and maturity. B2 2024-2026 LLM-agent-over-BIM-graph research (schema, PG vs RDF, accuracy, lessons). B3 linked/federated models and cross-model identity.
- No recommendation is made here. Facts and trade-offs only.

## Sources consulted

- buildingSMART `IFC4.3.x-development` (`master`) markdown for the entities (raw files, since the rendered docs site returns a Cloudflare challenge to curl): https://github.com/buildingSMART/IFC4.3.x-development/tree/master/docs/schemas
- buildingSMART `IFC5-development` (`main`): README, `Examples_FAQ.md`.
- W3C LBD CG: BOT spec https://w3c-lbd-cg.github.io/bot/ and `bot.ttl` (v0.3.2); FSO `fso.ttl` (v0.1.0); BEO `beo.ttl` (v1.0); OPM page.
- BrickSchema/Brick (`master`, release API), RealEstateCore/rec (`main`, release API, ReleaseNotes).
- `open223/docs.open223.info`, `open223/defs.open223.info` (`ontologies/223p.ttl`, 11,885 lines).
- Autodesk APS: AEC Data Model docs https://aps.autodesk.com/en/docs/aecdatamodel/v1 , the `llms-graphql.txt` dump of the GraphQL docs, two APS pricing blog posts.
- Speckle docs (`docs.speckle.systems`, raw `.md` pages: object-model, relations, linked-models, data-schema).
- Projects: willhl/BuildingGraph-Client-Revit, 2twenity/Speckle2Graph, jyrkioraskari/IFCtoLBD, PyPI `ifctoneo4j`, Revit MCP repos, Autodesk Revit Public MCP Server help page.
- Papers: arXiv 2504.16813, 2605.13236, 2610.30533, 2412.18702.
- Tool notes: GitHub API unauthenticated limit (60/h) was exhausted late, so some licences/dates are UNVERIFIED. WebSearch result lists were used only to locate URLs; every cited claim below was re-read from the URL given unless tagged "(search snippet only)".
- Today's date is 2026-12-03; "current" below means as of the pages fetched on that date.

---

## PART A: Candidate schemas

### A1. IFC 4.3 (ISO 16739-1:2024) relationship model; IFC 5 state

**Version, body, licence**
- ISO status: "[IFC] is published as [ISO 16739-1:2024](https://www.iso.org/standard/84123.html) and is the international open standard for building data exchange." - https://raw.githubusercontent.com/open223/docs.open223.info/main/reference/related-standards.md#L24
- The official repo says: "This is the official buildingSMART International repository for IFC 4.3.2.x and it will be the base for new versions of IFC." - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/README.md#L12. A search-result title shows "IFC 4.3.2.20251201 (IFC4X3_ADD2) under development" at https://ifc43-docs.standards.buildingsmart.org/IFC/RELEASE/IFC4x3/HTML/content/foreword.htm (search snippet only; the page itself is behind Cloudflare for curl).
- Licence of the spec text: "This work is licensed under the Creative Commons Attribution-NoDerivatives 4.0 International License." - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-output/master/LICENSE#L3

**Relationship model (objectified `IfcRel*` entities; each is a node with two role attributes)**
- Spatial containment: "This objectified relationship, _IfcRelContainedInSpatialStructure_, is used to assign elements to a certain level of the spatial project structure." and "an element can only be contained within a single spatial structure element." - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcProductExtension/Entities/IfcRelContainedInSpatialStructure.md#L3 and #L8. Non-hierarchical references go through `IfcRelReferencedInSpatialStructure` (same file#L10).
- Aggregation: "_IfcRelAggregates_ is a special type of general composition/decomposition (or whole/part) relationship". - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcKernel/Entities/IfcRelAggregates.md#L3
- Connectivity/ports: "An _IfcRelConnectsPorts_ relationship defines the relationship that is made between two ports at their point of connection." Attributes `RelatingPort`, `RelatedPort`. Ports are nested in the element: "Each of the ports is logically contained within the _IfcDistributionElement_ by using the ordered collection _IfcRelNests_." - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcProductExtension/Entities/IfcRelConnectsPorts.md#L3 and #L6
- Systems: "A system is an organized combination of related parts ... The grouping relationship to one or several instances of _IfcProduct_ (the system members) is handled by _IfcRelAssignsToGroup_." - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcProductExtension/Entities/IfcSystem.md#L3
- Type/instance: "The _IfcRelDefinesByType_ is a 1-to-N relationship ... Those objects then share the same object type, and the property sets and properties assigned to the object type." Occurrence properties override type properties of the same name. - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcKernel/Entities/IfcRelDefinesByType.md#L3 and #L14
- Space boundaries: "The space boundary defines the physical or virtual delimiter of a space by the relationship _IfcRelSpaceBoundary_ to the surrounding elements." 1st level and 2nd level (types A and B) are defined. - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcProductExtension/Entities/IfcRelSpaceBoundary.md#L3 and #L13-L16
- Hosting/openings: `IfcRelVoidsElement` and `IfcRelFillsElement` ("an objectified relationship between an opening element and an element that fills (or partially fills) the opening element", `IfcRelFillsElement.md#L3`) - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcProductExtension/Entities/IfcRelFillsElement.md
- Classification: `IfcRelAssociatesClassification` "handles the assignment of a classification item ... to object occurrences ... or object types" - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcKernel/Entities/IfcRelAssociatesClassification.md#L3 (relevant to the later Uniclass/OmniClass stage).
- Identity: `IfcRoot.GlobalId` is "Assignment of a globally unique identifier within the entire software world." - https://raw.githubusercontent.com/buildingSMART/IFC4.3.x-development/master/docs/schemas/core/IfcKernel/Entities/IfcRoot.md#L16

**Weakness / format**
- Native serialisation is EXPRESS/STEP; RDF form is ifcOWL (A2); property-graph form is whatever a converter makes (B1). The LLM-over-IFC paper says IFC "allows for multiple ways to represent the same product information" and that LLMs "face limitations due to the complex hierarchy of the IFC data" - https://arxiv.org/abs/2504.16813 (abstract) .

**IFC 5 state**
- The IFC5 repo says "These examples are the result of years of work" but they are "**preliminary**" with "**Incomplete Features**: Many features of IFC 5 have not been fully explored or implemented", and "Do not create derivatives of these examples". - https://raw.githubusercontent.com/buildingSMART/IFC5-development/main/README.md#L5-L14 and #L24 (approx lines)
- Model: JSON "objects" that "can refer to 'children' and can 'inherit'", composed in layers ("By adding that file as a new 'layer' to the composition"); "There will not be STEP syntax in IFC 5." - https://raw.githubusercontent.com/buildingSMART/IFC5-development/main/Examples_FAQ.md#L10-L24 (approx)
- Repo last pushed 2026-09-08 (GitHub API, https://api.github.com/repos/buildingSMART/IFC5-development), licence field null. A 2026 conference paper calls it "IFC5 alpha ... heavily inspired by Universal Scene Description" (search snippet only, https://ec-3.org/publication/ec32026_340/). Verdict from sources: alpha examples only, not a stable schema. No release date found.

**Mappings**: IFC to BOT via IFCtoLBD (B1); IFC to ifcOWL (A2); no standard IFC-to-223P mapping: "No standard guidance currently exists for this mapping" - https://raw.githubusercontent.com/open223/docs.open223.info/main/reference/related-standards.md#L31

### A2. ifcOWL

- What it is: buildingSMART-hosted OWL form of the EXPRESS schema. The repo lists "IFC2X3_Final, IFC2X3_TC1, IFC4, IFC4_ADD1, IFC4_ADD2" ontologies "generated using the software available at https://github.com/pipauwel/EXPRESStoOWL". - https://raw.githubusercontent.com/buildingSMART/ifcOWL/master/README.md#L3-L9 (approx)
- IFC 4.3: no official single TTL found. A buildingSMART forum post (2024-04-12): "I expected it to be published as the prior version in one easily reachable TTL file. IFC 4.3 is however published in more documentation like style ... requesting text/turtle returned nothing" - https://forums.buildingsmart.org/t/where-to-access-owl-serialization-of-the-ifc-4-3/5296. A generated draft exists at `https://w3id.org/ifc/IFC4X3_ADD2#` ("This ifcOWL ontology is automatically generated from the EXPRESS schema 'IFC4X3_A...'") - https://cramonell.github.io/ifc/ifcowl/IFC4X3_ADD2/actual/index-en.html . Whether it is official: UNVERIFIED.
- Design criteria (search snippet only): OWL 2 DL, match EXPRESS closely, support instance data conversion - Pauwels and Terkaj 2016, "EXPRESS to OWL for construction industry". Not fetched; see Not verified.
- Weakness: EXPRESS lists become linked-list nodes, so "a Cartesian point needs several triples, including list:hasNext links, which makes geometry data bulky" (search snippet only) - https://www.scitepress.org/Papers/2021/105323/105323.pdf . The same snippet source lists "hard to read in SPARQL" for RDF lists - https://www.slideshare.net/slideshow/egicepresentation/50547751 (not fetched).
- Format: RDF/OWL-native. Mappings: BOT/LBD is the simplified alternative derived from IFC (A3). Adoption: the LBD pipeline (IFCtoLBD) exists largely to avoid raw ifcOWL; evidence in B1.

### A3. BOT and the Linked Building Data stack

**BOT**
- "The Building Topology Ontology (BOT) is a minimal ontology for describing the core topological concepts of a building." - https://w3c-lbd-cg.github.io/bot/
- Version/date/licence from the Turtle: `owl:versionInfo "0.3.2"`, `dcterms:modified "2020-07-31"`, "This work is licensed under a Creative Commons Attribution License." - https://w3id.org/bot (content-negotiated Turtle; header lines 3, 42-44).
- Classes: `bot:Zone` (Site, Building, Storey, Space), `bot:Element`, `bot:Interface`; these are `owl:disjointWith` each other - bot.ttl#L211-L258 (approx). Quote: "An instance of bot:Zone can contain other bot:Zone instances ... Finally, a bot:Zone can instantiate three relations to bot:Element, which are either contained in (bot:containsElement), adjacent to it (bot:adjacentElement) or intersecting (bot:intersectingElement)." - https://w3c-lbd-cg.github.io/bot/ (rendered page, Zone definition).
- Relations listed: `adjacentElement, adjacentZone, containsElement, containsZone, interfaceOf, intersectingElement, hasBuilding, hasElement, hasSubElement, hasStorey` (plus a 3D-model link) - https://w3c-lbd-cg.github.io/bot/ (property index). `bot:containsZone` is transitive (same page).
- Fit: spatial containment yes; adjacency yes; hosting/type-instance/MEP connectivity/properties/links: none in BOT itself (by design "minimal"). Absence of a hosting relation is inferred from the property list above, not from a stated rule.
- Last release 2020-07 (see versionInfo): stable but not actively versioned. Adoption: output format of IFCtoLBD and ifctoneo4j (B1).

**Companions (all W3C LBD CG, from their Turtle)**
- OPM (Ontology for Property Management): "an ontology for describing temporal properties that are subject to changes as the building design evolves." Property levels 1-3 are exposed by ifctoneo4j (`properties_level=1|2|3`) - https://w3c-lbd-cg.github.io/opm/ and https://pypi.org/project/ifctoneo4j/ . PROPS (`https://w3id.org/props`): could not be fetched (HTTP returned a 3-line stub). UNVERIFIED.
- FSO (Flow Systems Ontology): "an ontology for describing interconnected systems with material or energy flow connections, and their components." `owl:versionInfo "0.1.0"`, modified 2020-08-06, licence CC BY 1.0; relations include "feeds fluid to", "transfers heat to/from" - https://w3id.org/fso (header lines 20-32, 136, 302). Flow direction is carried on the relation, not on a port object.
- BEO (Built Element Ontology): "based on the Product ontology described in IFC", `owl:versionInfo "1.0"`, date 2024/04/11, 353 `owl:Class` lines - https://w3id.org/beo (lines 14-21). MEP ontology `https://w3id.org/mep`: HTTP 404 ("Not Found"); UNVERIFIED.
- Format: RDF/OWL-native. Property-graph use is by loading BOT-shaped data into Neo4j (ifctoneo4j, B1).

### A4. Brick Schema

- Current: v1.5.0, published 2026-10-29 (nightly builds daily) - https://api.github.com/repos/BrickSchema/Brick/releases (release list). Licence: "open-source, BSD-licensed" and GitHub reports BSD-3-Clause - https://raw.githubusercontent.com/BrickSchema/Brick/master/README.md#L6 ; https://api.github.com/repos/BrickSchema/Brick .
- Governance: Brick consortium; ASHRAE BACnet committee, Project Haystack and Brick announced collaboration feeding ASHRAE 223P (search snippet only) - https://www.ashrae.org/about/news/2018/ashrae-s-bacnet-committee-project-haystack-and-brick-schema-collaborating-to-provide-unified-data-semantic-modeling-solution
- What it is: "An RDF class hierarchy describing the various building subsystems and the entities and equipment therein; a minimal, principled set of relationships ... a directed graph; a method of encapsulation for composing complex components" - README#L8-L10.
- Relations (from `bricksrc/relationships.py`): `feeds`/`isFedBy`, `hasPoint`/`isPointOf`, `hasLocation`/`isLocationOf`, plus `hasPart`/`isPartOf` - https://raw.githubusercontent.com/BrickSchema/Brick/master/bricksrc/relationships.py#L91-L140 (approx). v1.5.0 adds `brick:Controller`, `controls`/`isControlledBy`, `hosts`/`isHostedBy` (for BAS points, not walls) and plants "with SHACL shapes for how plants are composed with `rec:includes`" - https://api.github.com/repos/BrickSchema/Brick/releases (v1.5.0 body).
- Fit against our list: equipment/point/location metadata yes; MEP flow only as coarse `feeds` between equipment (no ports/connectors/medium); no geometric hosting, no joins, no space boundaries, no link/federation; type/instance only via RDF class membership; properties as quantity/point semantics.
- Mappings: Brick locations were re-based on REC: REC 4.2 notes "Brick 1.4 deprecates its `brick:Location` domain in favour of `rec:Space`" - https://raw.githubusercontent.com/RealEstateCore/rec/main/ReleaseNotes.md#L3-L8 (approx). 223 to Brick: Brick `Point` classes can annotate 223 `Property` instances - https://raw.githubusercontent.com/open223/docs.open223.info/main/guides/brick-rec.md#L10-L35 . BuildingMOTIF "creating, validating, and translating semantic models in ASHRAE 223P, Brick, and Haystack" (search snippet only) - https://www.energy.gov/cmei/buildings/semantic-modeling-and-interoperability . IFC to Brick: none found. UNVERIFIED.
- Format: RDF/OWL+SHACL native; property-graph use needs a converter (not found). Adoption: BMS/analytics; a Brick user list was not fetched. UNVERIFIED.

### A5. ASHRAE Standard 223P

- Status: the open223 docs say "This site is developed in conjunction with the ASHRAE Standard 223 project committee. However, it is not an official ASHRAE product" and describe the "*proposed* ASHRAE Standard 223, ***Semantic Data Model for Analytics and Automation Applications in Buildings***" - https://raw.githubusercontent.com/open223/docs.open223.info/main/intro.md#L3-L8 (page text may lag). A reseller listing shows "ASHRAE 223-2026 ... (ANSI Approved)" and ASHRAE ran a public review 2025-06-27 to 2025-08-11 (search snippets only; https://store.accuristech.com/info/ashrae.html , https://www.ashrae.org/file%20library/technical%20resources/standards%20and%20guidelines/standards%20actions/sajun_27_2025.pdf). Published edition and date: UNVERIFIED.
- Ontology file: `223p.ttl`, 11,885 lines; namespace `http://data.ashrae.org/standard223#`; imports `http://data.ashrae.org/standard223/1.0/model/all`; about 486 lines declaring `a s223:Class` - https://raw.githubusercontent.com/open223/defs.open223.info/main/ontologies/223p.ttl (grep counts; line 2326 imports). Licence of the TTL/repos: UNVERIFIED (no LICENSE file at `main`, HTTP 404).
- Connectivity model (strongest MEP match): `s223:Connection` "is the modeling construct used to represent the thing (e.g., pipe, duct, conductor, or free space) that is used to convey some Medium ... between two connectable things" (223p.ttl#L10193); `s223:ConnectionPoint` is "the abstract representation of the flange, wire terminal, or other physical feature where a connection is made" (#L10869); `Equipment`, `DomainSpace`s and `Junction`s can have connection points (`s223:Connectable`, #L10141); `s223:connectedTo` carries direction ("A is `connectedTo` B, means a direction of flow from A to B", #L10525); `s223:cnx` is the symmetric relation (#L9604).
- Systems/spaces: `s223:System` "A logical grouping of one or more pieces of `Equipment`, `Junction`s, or other `System`s for some functional purpose" with `hasBoundaryConnectionPoint` (#L7884); `s223:Zone` (#L9704), `s223:DomainSpace` (#L9763), `s223:PhysicalSpace` (#L8328); properties via `s223:Property`, quantities via QUDT.
- Scope: "automated fault detection and diagnostics, building system commissioning, digital twins..." - https://raw.githubusercontent.com/open223/docs.open223.info/main/explanation/purpose_scope.md#L11-L17 (approx). It models "how systems are connected for analytics and automation", while IFC covers "the geometry and product layer" - related-standards.md#L27-L29.
- Weaknesses: no geometry, no hosting/joins, no space boundaries, no link/federation; size (hundreds of classes) and SHACL-heavy validation; RDF-only. Documentation notes "closed world assumption" page exists - https://raw.githubusercontent.com/open223/docs.open223.info/main/explanation/closed_world_assumption.md .
- Mappings: with Brick/REC as a layer ("neither obviates nor requires" them) - brick-rec.md#L8-L9; with IFC: none standard (above); PROV-O for provenance - related-standards.md#L70.

### A6. RealEstateCore (REC)

- Current: v4.2.0 published 2026-11-19 (v4.1.0 2026-06-29; v4.0.0 2023-02-10) - https://api.github.com/repos/RealEstateCore/rec/releases . Licence BSD 3-Clause, "Copyright (c) 2022, RealEstateCore Consortium" - https://raw.githubusercontent.com/RealEstateCore/rec/main/LICENSE#L1-L3 . "RealEstateCore is not aiming to be a new standard, but we rather intend for it bridge existing standards" - README#L9 (approx).
- Structure: "Parthood is described using the `hasPart` and `isPartOf` relationships. Instances of a type can only have other instances of the same type as parts ... Spatial location is described using `locatedIn` and `isLocationOf`" and Space hierarchy "Region ... Sites ... Buildings ... Levels and Rooms"; `BuildingElement`, `Asset`, `Point` classes - https://raw.githubusercontent.com/RealEstateCore/rec/main/README.md#L17-L34 (approx). Equipment and Point hierarchies are "sourced from our collaboration with Brick Schema".
- Fit: spatial hierarchy and asset location yes; building-element classes (Facade, Wall, Slab) but no hosting/joins/ports/space-boundary; no link/federation. Also ships DTDLv2 (`RealEstateCore.DTDLv2.jsonld` in the repo tree) - https://github.com/RealEstateCore/rec .
- Relation to Brick: shared equipment/point hierarchy and Brick 1.4 relocation of locations to `rec:Space` (A4); Brick 1.5.0 uses `rec:includes`. BOT comparison: REC's `Space` "is comparable to a Zone in the BOT ontology" - README#L25.
- Format: RDF/OWL (SHACL not checked); Adoption: used with Azure Digital Twins DTDL (repo contents); other adoption evidence UNVERIFIED.

### A7. Autodesk AEC Data Model API (Autodesk Platform Services)

- What: "a GraphQL-based API that provides the ability to directly interact with granular AEC data in the cloud without the need of building custom plug-ins" and "At launch, the API is read-only for querying elements and their properties data from published Revit 2024 and later version models." - https://aps.autodesk.com/en/docs/aecdatamodel/v1 (fetched with a browser User-Agent). Design: "has taken inspiration from the Entity Component System (ECS) design concept" - same page. Extensibility mutations for custom properties are listed under "Common uses" (same page).
- Entities: Hub > Project > Folder > `ElementGroup` (a full Revit model, versionable) > `Element` ("single building element instance with properties & references"), `PropertyDefinition`/`Property` - https://aps.autodesk.com/llms-graphql.txt#L2925-L2940 (approx).
- Relationships: only through references. `ReferenceProperty` is "A reference property which describes relationship between elements"; queries use `referencedBy(name: "Type")` and `includeReferencesProperties: "Type"`; filters like `'reference.Structural Material'==<id>` - https://aps.autodesk.com/en/docs/aecdatamodel/v1/reference/objects/element/ ; llms-graphql.txt#L722, #L796, #L853 (approx). Typical reference names seen are `Type` and `Structural Material`. A documented list of all reference names (host, level, room, connectors, MEP systems): UNVERIFIED (reference pages in the dump show headings only).
- Identity: `ElementAlternativeIdentifiers { externalElementId (id in AEC docs), revitElementId }` - https://aps.autodesk.com/en/docs/aecdatamodel/v1/reference/objects/elementalternativeidentifiers/ . Revit UniqueId is not listed there.
- Links/federation: the docs fetched do not mention Revit linked models. UNVERIFIED.
- Offline/local: none found. Models "are hosted on the Autodesk Construction Cloud (ACC) platform across multiple regions"; "If you have an Autodesk Docs subscription, you can enable your ACC account to extract data to AEC Data Model at no additional cost" (llms-graphql.txt#L27, #L85 approx). A live, unsaved, local session is not queryable via this API (inferred: API reads "published" models). The harness's model state would need publishing to ACC first.
- Licensing/entitlement: "AEC Data Model APIs: Pricing took effect on October 6, 2026."; "All customers will continue to have limited access through the APS Free tier"; paid via included monthly usage with a qualifying subscription, "Prepay with Flex or Pay as You Go"; AEC rate "apply only to Data Out ... measured in megabytes"; no charge for Data In or administration - https://aps.autodesk.com/blog/data-model-apis-included-subscriptions-plus-flexible-ways-scale . Rate limits exist (llms-graphql.txt#L383-L395).
- Format: GraphQL over a proprietary graph; not RDF. Mappings to IFC/BOT/Brick: none found.

### A8. Speckle object model

- Two coexisting formats. From 2026.9: "a **columnar property store** for querying and aggregation, and an **explicit relational layer** for how elements relate"; "There is no Proxy type anywhere in bundle data". Before 2026.9: directed tree Root Collection > Collections > DataObjects with Proxies for materials, levels, groups, instances - https://docs.speckle.systems/developers/object-model/overview.md
- Typed relations (the relational layer), "the live vocabulary": containment `SUBELEMENT`, `IN_COLLECTION`, `IN_MODEL` ("Which source model an object came from"), `IN_GROUP`, `IN_ROOM`, `IN_ASSEMBLY`, `ON_LEVEL`, `IN_SYSTEM`; connectivity `CONNECTS_TO` ("Directed connectivity. Scope distinguishes MEP flow, opening/room adjacency, and unscoped links"), `HOSTED_ON` ("door or window to wall"), `BOUNDS` ("Bounding wall to room"); geometry `DISPLAY`, `DISPLAY_INSTANCE`, `DEFINES_INSTANCE`, `PLACES`; materials `OBJECT_HAS_MATERIAL` - https://docs.speckle.systems/developers/object-model/relations.md#L40-L130 (approx; the page is generated Markdown)
- Fit: this vocabulary covers containment, MEP connectivity, hosting, room containment, levels, systems, and source-model grouping in one scheme. It has no port/connector object, no medium, no joins relation, and no external-knowledge hooks. "A connector emits only the types that exist in the source model" (relations.md).
- Revit element identity: "Key objects by source identity (`applicationId`)" (object-model overview). The legacy Revit connector row: hierarchy "File > Level > Category > Type", type `RevitObject`, proxies "RenderMaterial, Level, Group", extra "Reference Point Transform, Views" - https://docs.speckle.systems/developers/data-schema/connector-index.md#L87 . Whether `applicationId` equals Revit UniqueId or ElementId: UNVERIFIED.
- Linked Revit models: "one version of the host's model with every link placed as it is in Revit"; "each linked model gets its own collection, named after the linked file ... A file linked more than once gets numbered collections, such as `Site_1` and `Site_2`"; only `.rvt` links, "up to 100 per version"; "Read only" - https://docs.speckle.systems/connectors/revit/linked-models.md#L16-L17, #L135, #L170-L174 (approx).
- Licence/adoption: `speckle-server` is "Copyright (c) 2020-present AEC Systems. Portions of this software are licensed as follows:" (mixed, enterprise parts exist) - https://raw.githubusercontent.com/specklesystems/speckle-server/main/LICENSE ; `specklepy` Apache 2.0 - https://raw.githubusercontent.com/specklesystems/specklepy/main/LICENSE . Linking to Revit offline: connector publishes from the live Revit session ("Revit has already opened every loaded link, so the connector converts them on your computer") - linked-models.md#L65 (approx). Needs a Speckle server/account to hold the data.
- Format: property graph-like (flat objects, typed edges, columnar property rows). "This page does not document a query API or SQL surface" - object-model overview.md. Mappings to IFC/BOT/Brick: none found.

### A9. Revit-native property-graph schemas (open source, named)

- **willhl/BuildingGraph-Client-Revit** (MIT; C# Revit add-in to Neo4j via bolt; repo last pushed 2022-12-08, 29 stars; supersedes `willhl/GraphData-MEP`). "Publishes all ducts, pipes, cables trays and electrical circuits and their connections. Includes all Revit element parameter values on their respective Nodes and Edges. Includes relationships to levels, spaces, systems and element types." Labels seen in its Cypher: `RevitModel`, `Space`, `Terminal`, `Equipment`, `CableTray`, `Circuit`, `DBPanel`, `Section`, `Environment`; relationships `IS_IN`, `REALIZED_BY`, `IS_IN_SPACE`, `AIR_FLOW_TO`, `CABLETRAY_FLOW_TO`, `ELECTRICAL_FLOW_TO`, `FLOWS_TO_SPACE`, `BOUNDED_BY`, `IS_ON`, `IS_OF` - https://raw.githubusercontent.com/willhl/BuildingGraph-Client-Revit/master/README.md#L19-L24 and the "Example Graph Data Queries" section. Space boundaries are simplified ("currently only area and facing vector"). Links: not covered. Closest existing Revit-native analog for MEP+space graphs, but unmaintained.
- **Speckle2Graph** (PyPI 0.0.5, 2026-01-21, "Currently in alpha"): Speckle objects to Neo4j, "Support for Revit and IFC models via Speckle ... Extensible for custom ontologies"; reads published Speckle data, not the live model - https://raw.githubusercontent.com/2twenity/Speckle2Graph/main/README.md ; https://pypi.org/project/speckle2graph/
- **Revit MCP servers (tool-oriented, no graph schema found):** `mcp-servers-for-revit/mcp-server-for-revit-python` ("20 tools", pyRevit Routes bridge) - https://raw.githubusercontent.com/mcp-servers-for-revit/mcp-server-for-revit-python/main/README.md#L8, #L63-L69; `bimwright/rvt-mcp` (Apache-2.0, "257 typed tools across 24 toolsets", "inspect parameters and relationships", "manage rooms/areas/spaces, Revit/CAD links, and shared coordinates") - https://raw.githubusercontent.com/bimwright/rvt-mcp/main/README.md#L34-L47 . Other repos named in search results (shuotao, oakplank, Sam-AEC, schauh11) were not read: UNVERIFIED.
- **Autodesk Revit Public MCP Server** (Technical Preview): STDIO, "Revit 2027.2 or later", Read/Write/Experimental tool sets; "retrieving element information, opening views, exporting views, selecting elements" - https://help.autodesk.com/cloudhelp/ENU/ADSKMCP-RevitMcp/files/ADSKMCP_RevitMcp_revit_mcp_server_html.html . A graph or relationship schema in it: UNVERIFIED (per-tool reference not fetched). Open-source claim is from a secondary article only (https://dev.to/gentic_news/autodesk-open-sources-revit-mcp-server-for-ai-cad-workflows-508o , not verified).
- Conclusion from sources (fact, not recommendation): no maintained open-source project was found that defines a Revit property-graph schema covering links, connectors, hosting, joins and boundaries together. The nearest are BuildingGraph (MEP+spaces, 2022) and Speckle's relation set (A8).

---

## PART B: Prior art

### B1. IFC/Revit-to-graph pipelines and tools

| Tool | Output | Version/date | Licence | Maturity evidence |
|---|---|---|---|---|
| IFCtoLBD | RDF (BOT, OPM, props) as Turtle, JSON-LD, ICDD | dev 2.56.0; stable 2.49.0; pushed 2026-12-02 | Apache-2.0 | active; "supports IFC STEP, IFC/XML, and IFC/JSON"; Java 21 - https://raw.githubusercontent.com/jyrkioraskari/IFCtoLBD/master/README.md#L5-L14 |
| ifctoneo4j | LBD/BOT-shaped property graph in Neo4j | 0.1.2, 2026-10-21 | Apache-2.0 | young; example output "ParseResult(nodes=187, rels=186, elements=93)"; uses ifcopenshell; flags `--geometry --interfaces` - https://pypi.org/project/ifctoneo4j/ |
| IfcOpenShell | IFC read/write library (basis of the above) | v0.8.0 tag | LGPL | mature - https://raw.githubusercontent.com/IfcOpenShell/IfcOpenShell/v0.8.0/README.md#L10 |
| Iranmanesh et al. converter | IFC to Neo4j labelled with raw `IfcRel*` entities | 2025 paper | code link anonymised | research code - see B2 |
| BuildingGraph-Client-Revit | live Revit to Neo4j | last push 2022 | MIT | prototype (A9) |
| Speckle2Graph | Speckle to Neo4j | 0.0.5, 2026-01 | not read | alpha (A9) |

- IFCtoLBD keeps IFC structure visible via BOT: its outputs are "small subject-relationship-value facts, called RDF triples" and can be "Export by space or zone" - IFCtoLBD README#L5-L25.
- Raw IFC-to-graph is large: "The produced graph from this IFC file contains 47310 nodes and 82652 edges" for what the authors call a "small-scale building model" - https://arxiv.org/pdf/2504.16813 (Stage 2 text). Their Cypher traverses `(IfcWall)-[]-(IfcRelDefinesByProperties)-[]-(IfcPropertySet)-[]-(IfcPropertySingleValue)`, so each objectified relationship is a node, adding hops.
- Revit-native direct export vs IFC: BuildingGraph (A9) is the only direct Revit-to-Neo4j exporter found with a documented schema.

### B2. 2024-2026 LLM agents over BIM graphs

- **Iranmanesh, Saadany, Vakaj, "LLM-assisted Graph-RAG Information Extraction from IFC Data"** (arXiv 2504.16813, 2025-04-23): IFC to Neo4j property graph; GPT-4o writes Cypher with "Schema constraints", "Specific formatting rules", "Few-shot learning examples"; text says graph knowledge gives "(with 68% accuracy)"; limitation stated: "its performance degrades with complex graph paths and multiple entity references" - https://arxiv.org/pdf/2504.16813 (lines 76-82, 234-246, 446-456 of the pdftotext output). Accuracy per question category not extracted. Benchmark = 60 author-written questions on one building.
- **Survey in IFC-MCQ (arXiv 2610.30533):** ASK-BIM (Ibba, Alonso, Recupero, Data & Knowledge Engineering 164, 102581, 2026) is the RDF example: "converts an IFC model into a knowledge graph and uses an LLM to generate SPARQL queries ... evaluated on a single multi-storey building against a manually created set of 28 questions". Avgoren (TUM master's thesis, 2025): Neo4j; "the authors reduce the full set of IFC relationships to a smaller number of core types (e.g., hasStorey, hasSpace) to lower the reasoning complexity for the LLM"; 135 questions. BIMConverse (Pacheco and Berkmiller, 2024): GraphRAG with Cypher, "Qualitative examples; no formal grading" - https://arxiv.org/html/2610.30533 (related-work table, lines ~304-440 of the stripped HTML). Thesis and ASK-BIM papers themselves were not opened.
- **IfcLLM** (arXiv 2605.13236, 2026-05-13): "combines complementary relational and graph representations, routing each query type to the more suitable backend"; "Evaluated on 30 query scenarios across three IFC models, the top-performing configuration achieved 96% accuracy"; motivation: a single representation "is not equally suited to attribute retrieval and spatial reasoning" - https://arxiv.org/abs/2605.13236
- **IFC-MCQ** (arXiv 2610.30533): benchmark of 1,177 items (Stage 1); 17 LLMs; "14 exceed 95% overall accuracy" with a tool agent over IfcOpenShell. Multi-choice items expose "incomplete relational retrieval"; the code agent drops most on "Openings and fillings (OPN), Geometry (GEO), Spatial structure (SPA), Material association (MAT), and Space boundaries (BND)"; on larger IFC models "truncated tool outputs" contributed to lower accuracy - https://arxiv.org/html/2610.30533 (Results sections, lines ~1777-2093). Note this is a tool-agent over IFC objects, not a graph database.
- **Schema size / RDF vs PG (general, not BIM):** CypherBench argues "modern RDF knowledge graphs ... are less efficient for LLMs due to overly large schemas that far exceed the typical LLM context window, use of resource identifiers, overlapping relation types and lack of normalization" and proposes property-graph views queried with Cypher; headline numbers (gpt-4o 60.18% execution accuracy) are from a search snippet, not re-read - https://arxiv.org/abs/2412.18702 . VeriCypher (arXiv 2511.08274) states Cypher "must align with schema structure, traversal direction, property keys, and literal entity values" - https://arxiv.org/abs/2511.08274 . No head-to-head text-to-SPARQL vs text-to-Cypher study on the same graph was found; any direct comparison is UNVERIFIED.
- Pattern across the above (stated facts, not advice): systems that scored well either shrank the relationship vocabulary (Avgoren), added a second representation (IfcLLM), or avoided a graph query language for a typed tool surface (IFC-MCQ tool agent).

### B3. Linked/federated models and cross-model identity

- IFC: identity is `IfcRoot.GlobalId` ("globally unique identifier within the entire software world", A1). IFC has no relationship that points from one file's element to another file's element (not found in the entities read). A federation mechanism (ICDD, ISO 21597 link sets) exists but was not read: UNVERIFIED. IFCtoLBD can write "an ICDD package containing the original IFC and separate Linked Building Data submodels" (IFCtoLBD README#L25-L30 approx).
- Revit API (local reference): `RevitLinkInstance` ("Represents an instance of a RevitLinkType", `GetLinkDocument` returns the linked document); `Instance.GetTotalTransform`; `Element.UniqueId` ("A stable unique identifier for an element within the document"); `BoundarySegment.ElementId` is the link instance id for boundaries from a linked element - `C:\Users\mattycakes\.claude\skills\revit-api\references\2024\Autodesk.Revit.DB.5.P-S.md:4722-4725`, `...DB.4.I-P.md:421`, `...DB.3.D-I.md:1242`, `...DB.1.A-B.md:721`. So cross-model identity in Revit is (link instance, UniqueId in linked doc) plus a transform; "within the document" means UniqueId is not guaranteed unique across models (inference from the doc wording).
- Speckle: per-link collection named after file, repeated links numbered `Site_1`, `Site_2`; `IN_MODEL` relation records which source model an object came from; objects keyed by `applicationId` (A8).
- AEC Data Model: `ElementAlternativeIdentifiers` gives `externalElementId` and `revitElementId` per ElementGroup (A7); link handling UNVERIFIED.
- BuildingGraph: every element hangs off a `RevitModel` node via `IS_IN` (A9 queries `(RevitModel)<-[:IS_IN]-(ModelElement)`); one-model scope, links not covered.
- 223P / Brick / REC / BOT: no federation construct; identifiers are IRIs minted by the modeller.
- Shared coordinates across models: none of the schemas read stores a link transform as a first-class edge attribute, except Speckle's instance placements (`DISPLAY_INSTANCE`: "Instance that renders with a transform", relations.md) . Others UNVERIFIED.

---

## Comparison table

Legend: Y = modelled natively per sources above; P = partial/indirect; N = not found in sources; ? = UNVERIFIED.

| Candidate | Links/federation | MEP connectivity | Hosting | Spatial containment/boundaries | Type/instance | Properties | Native format | Maturity (date) | Licence |
|---|---|---|---|---|---|---|---|---|---|
| A1 IFC 4.3 | P (GlobalId per file; no cross-file rel) | Y (IfcPort, IfcRelConnectsPorts, IfcDistributionSystem) | Y (voids/fills) | Y (containment, IfcRelSpaceBoundary) | Y (IfcRelDefinesByType) | Y (psets) | EXPRESS/STEP | ISO 16739-1:2024; 4.3.2.x | CC BY-ND 4.0 |
| A1 IFC 5 | ? | ? | ? | P (tree) | ? | P | JSON layers | alpha, repo 2026-09 | none stated |
| A2 ifcOWL | as IFC | as IFC | as IFC | as IFC | as IFC | as IFC | RDF/OWL | IFC4_ADD2; IFC4X3 draft unofficial? | ? |
| A3 BOT (+FSO/BEO/OPM) | N | P (FSO flow, no ports) | N | Y (zones, adjacency) | N | P (OPM) | RDF/OWL | BOT 0.3.2 (2020); FSO 0.1.0 (2020); BEO 1.0 (2024) | CC BY (BOT), CC BY 1.0 (FSO) |
| A4 Brick | N | P (`feeds`) | N | P (location) | P | P (points) | RDF/OWL+SHACL | 1.5.0 (2026-10-29) | BSD-3 |
| A5 ASHRAE 223P | N | Y (Connection, ConnectionPoint, medium, system) | N | P (zones, domain spaces) | P | Y (Property, QUDT) | RDF+SHACL | proposed/approved ?; TTL pushed 2026-10 | ? |
| A6 REC | N | N | N | Y (Space hierarchy) | P | P | RDF/OWL, DTDL | 4.2.0 (2026-11-19) | BSD-3 |
| A7 AEC Data Model | ? | ? (references only) | ? | ? | Y (`Type` reference) | Y | GraphQL (cloud) | pricing from 2026-10-06 | commercial, free tier |
| A8 Speckle | Y (IN_MODEL, per-link collection) | Y (CONNECTS_TO, IN_SYSTEM) | Y (HOSTED_ON) | Y (IN_ROOM, ON_LEVEL, BOUNDS) | P (type as property) | Y (columnar) | PG-like store | format change in 2026.9 | mixed OSS/enterprise |
| A9 BuildingGraph | N | Y (flow edges) | P | Y (spaces, BOUNDED_BY) | Y (element types) | Y | Neo4j LPG | last push 2022-12 | MIT |
| A9 Revit MCP repos | P (link tools) | ? | ? | ? | ? | Y | tool API | active | Apache-2.0 / MIT (varies) |

---

## Not verified

- IFC 5: release timeline, relationship model, licence (repo shows `license: null`). Tried: https://github.com/buildingSMART/IFC5-development , ifcx.dev not fetched.
- IFC 4.3 official OWL/TTL (ifcOWL for 4.3) and its licence. Tried: forum post above, `cramonell.github.io` draft.
- IFC 4.3 rendered doc pages (`ifc43-docs.standards.buildingsmart.org`): blocked by Cloudflare for curl, so the foreword/version statement is search-snippet only.
- Pauwels/Terkaj 2016 and the EG-ICE list critique: only snippets, PDFs not opened.
- PROPS ontology (`https://w3id.org/props` returned a 3-line stub) and MEP ontology (`https://w3id.org/mep` 404).
- ASHRAE 223 publication status and date (docs say "proposed"; a reseller says "ANSI Approved" 2026); licence of 223p.ttl and open223 repos.
- Brick adopter list; any IFC-to-Brick mapping; BuildingMOTIF translation detail (only a DOE summary snippet).
- REC adoption evidence beyond the DTDL file; REC SHACL status.
- AEC Data Model: linked-model handling, the full list of reference names (host, level, room, connector, system), Revit UniqueId exposure, any local/offline mode. Tried: https://aps.autodesk.com/en/docs/aecdatamodel/v1 , `llms-graphql.txt` (field lists stripped), element and alternative-identifier reference pages.
- Speckle: whether `applicationId` = Revit UniqueId; exact licence split in `speckle-server`.
- Speckle2Graph licence; BuildingGraph post-2022 forks.
- Autodesk Revit Public MCP Server: tool list, graph/relationship content, open-source status (secondary article only), GitHub URL.
- Other community Revit MCP repos (shuotao, oakplank, Sam-AEC, schauh11): not read.
- Per-category accuracy in arXiv 2504.16813 (only the "68%" phrase and limitation were read); ASK-BIM and Avgoren primary documents; CypherBench numbers (snippet); any direct text-to-SPARQL vs text-to-Cypher comparison on one graph.
- ICDD (ISO 21597) and any cross-file IFC link mechanism; Revit-to-IFC GUID derivation from UniqueId; whether any schema stores link transforms as edge attributes.
