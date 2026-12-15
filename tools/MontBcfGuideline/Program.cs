// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

// Generates the guidelines of bcfMaint (SchemaVersion 3.0, PBI 9980 and 9982):
//   _docker/gaeco/mont-bcf.guideline           mont:BcfTopicReference, mont:BcfDocument and the extension
//                                          enumerations (topic type, status, label, stage, priority)
//   _docker/gaeco/blink-maintenance.guideline  IOF Maintenance classes bcfMaint writes (failure event,
//                                          states, maintenance activity) with their values
// Usage: dotnet run -- [ontology folder]
// Input is ontology/mont-bcf-catalog.json, the single source the server embeds (BR-14). Identifiers are
// fixed, so a regenerated file upserts the same guideline in the GuidelineService. Pattern: BACtwin
// tools/MontBactwinGuideline.
using System.Text.Json;
using Guideline.Model.Enums;
using Guideline.Model.Model;
using GuidelineModelIO;

// Reads the catalog from ontology/, writes the guidelines into the package's gaeco/ folder.
var ontology = Path.Combine("..", "..", "ontology");
var folder = args.Length > 0 ? args[0] : Path.Combine("..", "..", "_docker", "gaeco");
using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(ontology, "mont-bcf-catalog.json")));
var root = catalog.RootElement;
var version = root.GetProperty("version").GetString()!;

// ----- mont-bcf.guideline -----
var bcf = NewGuideline("mont-bcf", "7b2c4f10-6d3e-4a8b-9f51-2e7c0d4a6b31", "mont - BCF extension (bcfMaint)",
    $"Link nodes of BCF topics (maintenance requests) of the bcfMaint BCF server and the value sets of its project extensions (catalog {version}).",
    "mont BCF", version);
var linkSet = PropertySet(bcf, "mont-bcf", "BCF Topic Reference");
var cls = root.GetProperty("classification");
var link = Classification(cls.GetProperty("iri").GetString()!, cls.GetProperty("code").GetString()!, cls.GetProperty("name").GetString()!,
    cls.GetProperty("definition").GetString()!, version);
var sort = 0;
foreach (var p in root.GetProperty("properties").EnumerateArray())
    link.ClassificationProperties.Add(StringProperty(bcf, "mont-bcf", linkSet, p.GetProperty("iri").GetString()!, p.GetProperty("name").GetString()!,
        p.GetProperty("description").GetString()!, p.GetProperty("required").GetBoolean(), sort++));
bcf.Domain.Classifications.Add(link);

const string Document = "https://gaeco.ekkodale.com/ontology/mont/BcfDocument/";
var documentSet = PropertySet(bcf, "mont-bcf", "BCF Document");
var document = Classification("https://gaeco.ekkodale.com/ontology/mont#BcfDocument", "BcfDocument", "BCF Document",
    "A document of the bcfMaint Document Service, e.g. the proof of a done maintenance (USEC-001 9.5); the file lies in gaeco-s3. Subclass of mont:DigitalResource (mont-bcf.ttl).", version);
sort = 0;
foreach (var (local, name, description, required) in new[]
         {
             ("Name", "Name", "Display name: the file name (InstanceNaming).", true),
             ("bucket", "Bucket", "gaeco-s3 bucket of the file.", true),
             ("objectKey", "Object Key", "Object key of the file in the bucket.", true),
             ("mediaType", "Media Type", "Media type of the file.", false),
             ("documentGuid", "Document GUID", "guid of the document in the BCF Document Service.", true),
         })
    document.ClassificationProperties.Add(StringProperty(bcf, "mont-bcf", documentSet, Document + local, name, description, required, sort++));
bcf.Domain.Classifications.Add(document);

// The extension value sets: the source of the project extensions (BR-14). They are no properties of the
// link node - status, type etc. stay in the BCF server (BR-01) - so they are domain properties only.
const string Extensions = "https://gaeco.ekkodale.com/ontology/mont/BcfTopic/";
foreach (var (key, local) in new[] { ("topic_type", "topicType"), ("topic_status", "topicStatus"), ("topic_label", "topicLabel"), ("stage", "stage"), ("priority", "priority") })
{
    var list = root.GetProperty("extensions").GetProperty(key);
    var enumProperty = new PropertyEnum { StorageType = StorageType.String };
    var item = new PropertyEnumItem { ID = StableGuid("mont-bcf", $"enum|{local}"), Name = list.GetProperty("name").GetString()! };
    foreach (var value in list.GetProperty("items").EnumerateArray())
        item.Values[value.GetProperty("code").GetString()!] = value.GetProperty("label").GetString()!;
    enumProperty.Enums.Add(item);
    var id = Extensions + local;
    enumProperty.Identifier = id;
    enumProperty.ID = id;
    enumProperty.Code = key;
    enumProperty.Name = list.GetProperty("name").GetString()!;
    enumProperty.Description = $"BCF {key} of the bcfMaint project extensions (USEC-001 2.8). Not stored in the graph (BR-01).";
    enumProperty.Definition = enumProperty.Description;
    bcf.Domain.Properties.Add(enumProperty);
}

Write(bcf, Path.Combine(folder, "mont-bcf.guideline"));

// ----- blink-maintenance.guideline -----
const string Iof = "https://spec.industrialontologies.org/ontology/maintenance/Maintenance/";
const string Blink = "https://gaeco.ekkodale.com/ontology/blink/";
var blink = NewGuideline("blink-maintenance", "3e9a7c52-1b4d-4f86-a0c3-5d8e2f6b7a94", "BLINK maintenance (IOF Maintenance 202601)",
    "The IOF Maintenance classes bcfMaint writes for executed maintenance, failure events and states.",
    "BLINK maintenance", version);
var iofSet = PropertySet(blink, "blink-maintenance", "IOF Maintenance");
foreach (var (code, name, definition, prefix, timed) in new[]
         {
             ("FailureEvent", "Failure Event", "The event of a failure (IOF Maintenance 202601), written for a fault request (BR-10).", "FailureEvent", true),
             ("FailedState", "Failed State", "Maintenance state: the item cannot perform its function (IOF Maintenance 202601).", "MaintenanceState", false),
             ("DegradedState", "Degraded State", "Maintenance state: the item performs its function with reduced quality (IOF Maintenance 202601).", "MaintenanceState", false),
             ("OperatingState", "Operating State", "Maintenance state: the item performs its function (IOF Maintenance 202601).", "MaintenanceState", false),
             ("MaintenanceActivity", "Maintenance Activity", "An executed maintenance (IOF Maintenance 202601), written when a request is reported done (BR-08).", "MaintenanceActivity", true),
         })
{
    var classification = Classification(Iof + code, code, name, definition, version);
    classification.ClassificationProperties.Add(StringProperty(blink, "blink-maintenance", iofSet, $"{Blink}{prefix}/Name", "Name",
        "Display name (InstanceNaming).", true, 0));
    if (timed)
        classification.ClassificationProperties.Add(StringProperty(blink, "blink-maintenance", iofSet, $"{Blink}{prefix}/occurredAt", "occurred at",
            "ISO 8601 UTC; for the activity the time of the done report (USEC-001 9.5).", true, 1));
    blink.Domain.Classifications.Add(classification);
}

Write(blink, Path.Combine(folder, "blink-maintenance.guideline"));
return 0;

static Guideline.Model.Model.Guideline NewGuideline(string seed, string identifier, string name, string description, string domainName, string version)
{
    var guideline = new Guideline.Model.Model.Guideline
    {
        SchemaVersion = Guideline.Model.Model.Guideline.CurrentSchemaVersion,
        Identifier = identifier,
        ID = StableGuid(seed, "guideline-id"),
        Name = name,
        Description = description,
        Version = version,
    };
    guideline.ComplexData.Identifier = StableGuid(seed, "complexdata");
    guideline.ComplexData.ID = StableGuid(seed, "complexdata-id");
    guideline.Domain.Identifier = StableGuid(seed, "domain");
    guideline.Domain.ID = guideline.Domain.Identifier;
    guideline.Domain.Name = domainName;
    guideline.Domain.Version = version;
    return guideline;
}

static PropertySet PropertySet(Guideline.Model.Model.Guideline guideline, string seed, string name)
{
    var set = new PropertySet { Identifier = StableGuid(seed, "pset|" + name), ID = StableGuid(seed, "pset|" + name), Name = name };
    guideline.Domain.PropertySets.Add(set);
    return set;
}

static Classification Classification(string iri, string code, string name, string definition, string version) => new()
{
    // Parent stays empty: a parent can only be referenced inside the same guideline file; the subclass
    // edges (mont:DigitalResource, maint:MaintenanceState) are in the TTL files.
    Identifier = iri,
    ID = iri,
    Code = code,
    Name = name,
    Definition = definition,
    Description = definition,
    Version = version,
};

static ClassificationProperty StringProperty(Guideline.Model.Model.Guideline guideline, string seed, PropertySet set, string id, string name,
    string description, bool required, int sort)
{
    var property = new PropertySimple
    {
        StorageType = StorageType.String,
        Identifier = id,
        ID = id,
        Code = name,
        Name = name,
        Description = description,
        Definition = description,
    };
    if (guideline.Domain.Properties.All(p => p.Identifier != id))
        guideline.Domain.Properties.Add(property);
    return new ClassificationProperty
    {
        // Same identifier as the property: graph events key node properties by it.
        Identifier = id,
        ID = id,
        IsRequired = required,
        PropertyAssignment = new PropertySimpleAssignment { Property = property, ID = StableGuid(seed, "assignment|" + id) },
        PropertySet = set,
        SortNumber = sort,
    };
}

static void Write(Guideline.Model.Model.Guideline guideline, string path)
{
    var io = new GuidelineReaderWriter();
    io.GuidelineWrite(guideline, path);
    // Round trip: the reader the services use must accept the result.
    var check = io.GuidelineRead(path);
    Console.WriteLine($"Wrote {Path.GetFullPath(path)}: SchemaVersion {check.SchemaVersion}, " +
                      $"{check.Domain.Classifications.Count} classification(s), {check.Domain.Properties.Count} propert(ies)");
    foreach (var c in check.Domain.Classifications)
        Console.WriteLine($"  {c.Identifier} ({c.ClassificationProperties.Count} properties)");
}

// Deterministic GUID (MD5 of a name) so that every run writes the same file.
static string StableGuid(string seed, string name) =>
    new Guid(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes(seed + "|" + name))).ToString();
