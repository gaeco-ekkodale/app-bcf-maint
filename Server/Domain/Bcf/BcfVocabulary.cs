// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Security.Cryptography;
using System.Text;

namespace Gaeco.BcfMaint.Domain.Bcf;

/// <summary>
/// The <c>mont:</c> IRIs bcfMaint writes (ontology/mont-bcf.ttl, ontology/README.md). Property
/// identifiers are the guideline property identifiers, which are also the keys of the node properties
/// in graph events.
/// </summary>
public static class BcfVocabulary
{
    public const string MontNamespace = "https://gaeco.ekkodale.com/ontology/mont#";
    private const string MontProperties = "https://gaeco.ekkodale.com/ontology/mont/";

    public const string TopicReference = MontNamespace + "BcfTopicReference";
    public const string Document = MontNamespace + "BcfDocument";
    public const string IsAbout = MontNamespace + "isAbout";

    public const string TopicName = MontProperties + "BcfTopicReference/Name";
    public const string ApiBaseUrl = MontProperties + "BcfTopicReference/apiBaseUrl";
    public const string BcfVersion = MontProperties + "BcfTopicReference/bcfVersion";
    public const string ProjectId = MontProperties + "BcfTopicReference/projectId";
    public const string TopicGuid = MontProperties + "BcfTopicReference/topicGuid";
    public const string ServerAssignedId = MontProperties + "BcfTopicReference/serverAssignedId";

    public const string DocumentName = MontProperties + "BcfDocument/Name";
    public const string DocumentBucket = MontProperties + "BcfDocument/bucket";
    public const string DocumentObjectKey = MontProperties + "BcfDocument/objectKey";
    public const string DocumentMediaType = MontProperties + "BcfDocument/mediaType";
    public const string DocumentGuid = MontProperties + "BcfDocument/documentGuid";

    /// <summary>Namespace of every UUIDv5 node id bcfMaint writes.</summary>
    public static readonly Guid NodeIdNamespace = Guid.Parse("6b2f4e1a-9c3d-5e7f-8a1b-2c4d6e8f0a13");

    /// <summary>
    /// The graph node id of a topic: UUIDv5 over its guid (USEC-001 2.5). Every node bcfMaint derives
    /// from the topic (failure event, state, task, order, activity, proof) has its own suffix, so writing
    /// the same transition twice hits the same nodes (E4, BR-03, BR-08).
    /// </summary>
    public static Guid TopicNodeId(Guid topicGuid) => Uuid.V5(NodeIdNamespace, topicGuid.ToString("D"));

    public static Guid DerivedNodeId(Guid topicGuid, string role) =>
        Uuid.V5(NodeIdNamespace, $"{topicGuid:D}/{role}");

    public static Guid DocumentNodeId(Guid documentGuid) => Uuid.V5(NodeIdNamespace, $"document/{documentGuid:D}");
}

/// <summary>Name-based UUIDs (RFC 9562, version 5).</summary>
public static class Uuid
{
    public static Guid V5(Guid @namespace, string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var namespaceBytes = @namespace.ToByteArray(bigEndian: true);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var input = new byte[namespaceBytes.Length + nameBytes.Length];
        namespaceBytes.CopyTo(input, 0);
        nameBytes.CopyTo(input, namespaceBytes.Length);

        var hash = SHA1.HashData(input);
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // version 5
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC variant
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>
/// The maintenance model (BLINK, IOF Maintenance 202601, IFC 4.3) as IRIs. Bound from the
/// <c>Maintenance</c> configuration section, so a namespace decision of BLINK does not need a release.
/// Defaults: ontology/blink-maintenance.ttl and ontology/README.md.
/// </summary>
public sealed class MaintenanceVocabulary
{
    public const string SectionName = "Maintenance";

    private const string Ifc = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/class/";
    private const string IfcProp = "https://identifier.buildingsmart.org/uri/buildingsmart/ifc/4.3/prop/";
    private const string Iof = "https://spec.industrialontologies.org/ontology/maintenance/Maintenance/";
    private const string Blink = "https://gaeco.ekkodale.com/ontology/blink#";
    private const string BlinkProperties = "https://gaeco.ekkodale.com/ontology/blink/";
    private const string Gaeco = "https://gaeco.ekkodale.com/ontology/";

    /// <summary>Who writes ② IfcTask + IfcProjectOrder on acceptance (USEC-001 9.5): bcfMaint or the maintenance app (A8).</summary>
    public OrderWriter OrderWriter { get; set; } = OrderWriter.BcfMaint;

    public string TaskClass { get; set; } = Ifc + "IfcTaskMAINTENANCE";
    public string ProjectOrderClass { get; set; } = Ifc + "IfcProjectOrderMAINTENANCEWORKORDER";
    public string FailureEventClass { get; set; } = Iof + "FailureEvent";
    public string FailedStateClass { get; set; } = Iof + "FailedState";
    public string DegradedStateClass { get; set; } = Iof + "DegradedState";
    public string OperatingStateClass { get; set; } = Iof + "OperatingState";
    public string MaintenanceActivityClass { get; set; } = Iof + "MaintenanceActivity";

    public string HasMaintenanceState { get; set; } = Iof + "hasMaintenanceState";
    public string Initiates { get; set; } = Iof + "initiates";

    /// <summary>BFO "has participant" (BFO_0000057): failure event / activity -> element.</summary>
    public string HasParticipant { get; set; } = "http://purl.obolibrary.org/obo/BFO_0000057";

    public string Requests { get; set; } = Blink + "requests";
    public string RealizedBy { get; set; } = Blink + "realizedBy";

    /// <summary>IfcRelAssignsToProduct, IfcTTL scheduling domain: IfcTask -> element.</summary>
    public string HasAssignedElement { get; set; } = Gaeco + "hasAssignedElement";

    /// <summary>IfcRelAssignsToControl: IfcProjectOrder -> IfcTask (ontology/blink-maintenance.ttl).</summary>
    public string HasProjectOrderAssignment { get; set; } = Gaeco + "hasProjectOrderAssignment";

    public string IfcName { get; set; } = IfcProp + "Name";
    public string IfcIdentification { get; set; } = IfcProp + "Identification";
    public string IfcDescription { get; set; } = IfcProp + "Description";
    public string IfcStatus { get; set; } = IfcProp + "Status";

    public string EventName { get; set; } = BlinkProperties + "FailureEvent/Name";
    public string EventOccurredAt { get; set; } = BlinkProperties + "FailureEvent/occurredAt";
    public string StateName { get; set; } = BlinkProperties + "MaintenanceState/Name";
    public string ActivityName { get; set; } = BlinkProperties + "MaintenanceActivity/Name";
    public string ActivityOccurredAt { get; set; } = BlinkProperties + "MaintenanceActivity/occurredAt";

    /// <summary>The value of IfcTask.Status / IfcProjectOrder.Status.</summary>
    public string StatusAccepted { get; set; } = "angenommen";
    public string StatusCancelled { get; set; } = "storniert";
    public string StatusCompleted { get; set; } = "durchgeführt";
}

public enum OrderWriter
{
    /// <summary>bcfMaint writes IfcTask + IfcProjectOrder on acceptance.</summary>
    BcfMaint,

    /// <summary>A maintenance app reacts to the acceptance (A8); bcfMaint links to the IfcTask it finds.</summary>
    MaintenanceApp,
}
