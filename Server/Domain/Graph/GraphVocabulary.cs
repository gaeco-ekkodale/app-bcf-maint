// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

namespace Gaeco.BcfMaint.Domain.Graph;

/// <summary>
/// The classification and relation identifiers the building tree is derived from. Bound from the
/// <c>Graph</c> configuration section; the defaults are what the 2-Building use case of local-e2e
/// carries (observed on the state topic, see Server/README.md).
/// </summary>
public sealed class GraphVocabulary
{
    public const string SectionName = "Graph";

    private const string Ifc = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/";

    /// <summary>Portfolio-level buildings (Excel/IBPDI import). The entry points of the UI.</summary>
    public List<string> BuildingClasses { get; set; } = ["https://ibpdi.org/ontology/2.0/Building"];

    public string IfcProjectClass { get; set; } = Ifc + "IfcProject";

    public string IfcSiteClass { get; set; } = Ifc + "IfcSite";

    public string IfcBuildingClass { get; set; } = Ifc + "IfcBuilding";

    public string StoreyClass { get; set; } = Ifc + "IfcBuildingStorey";

    public string SpaceClass { get; set; } = Ifc + "IfcSpace";

    /// <summary>Classes reached by <see cref="ContainsElementRelation"/> that are not shown as elements.</summary>
    public List<string> NonElementClasses { get; set; } = [Ifc + "IfcOpeningElement"];

    /// <summary>Relations from a portfolio building to the IfcBuildings of its models (gaeco links ontology).</summary>
    public List<string> BuildingToModelRelations { get; set; } =
    [
        "http://gaeco.example.org/links#BuildingHasIfcBuilding",
    ];

    /// <summary>IfcRelAggregates as a graph relation: project -> site -> building -> storey -> space.</summary>
    public string AggregatesRelation { get; set; } = "https://gaeco.ekkodale.com/ontology/aggregates";

    /// <summary>IfcRelContainedInSpatialStructure: storey (or space) -> element.</summary>
    public string ContainsElementRelation { get; set; } = "https://gaeco.ekkodale.com/ontology/containsElement";

    /// <summary>Portfolios (IBPDI): the operator specification applies per portfolio.</summary>
    public string PortfolioClass { get; set; } = "https://ibpdi.org/ontology/2.0/Portfolio";

    public string PortfolioHasBuildingRelation { get; set; } = "https://ibpdi.org/ontology/2.0/portfolioHasBuilding";

    /// <summary>The operator's building code on the IBPDI building (Orts-BAS proposal).</summary>
    public string BuildingCodeProperty { get; set; } = "https://ibpdi.org/ontology/2.0/Building/BuildingCode";

    /// <summary>Systems (Anlagen, USEC-001 9.4.1): IfcSystem and its subclasses.</summary>
    public List<string> SystemClasses { get; set; } =
    [
        Ifc + "IfcSystem",
        Ifc + "IfcDistributionSystem",
        Ifc + "IfcDistributionCircuit",
        Ifc + "IfcBuildingSystem",
        Ifc + "IfcBuiltSystem",
        Ifc + "IfcStructuralAnalysisModel",
        Ifc + "IfcZone",
    ];

    /// <summary>Equipment without IFC (Schema2Graph, ASHRAE 223P), linked via authoring_tool_id (A4).</summary>
    public List<string> EquipmentClasses { get; set; } = ["http://data.ashrae.org/standard223#Equipment"];

    /// <summary>Relations from a container to its systems (IfcRelServicesBuildings, IfcRelAssignsToGroup).</summary>
    public List<string> SystemRelations { get; set; } =
    [
        "https://gaeco.ekkodale.com/ontology/servicesBuildings",
        "https://gaeco.ekkodale.com/ontology/assignsToGroup",
    ];

    /// <summary>Classes a topic may be linked to besides elements (the range of mont:isAbout in mont-bcf.ttl).</summary>
    public IEnumerable<string> LocationClasses => [IfcBuildingClass, StoreyClass, SpaceClass];

    /// <summary>The spatial structure: never shown as elements.</summary>
    public IEnumerable<string> SpatialClasses =>
        BuildingClasses.Concat([IfcProjectClass, IfcSiteClass, IfcBuildingClass, StoreyClass, SpaceClass]);

    public bool IsBuilding(string classification) => BuildingClasses.Contains(classification);
}
