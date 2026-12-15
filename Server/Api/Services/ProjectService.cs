// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Gaeco.BcfMaint.Api.Bcf;
using Gaeco.BcfMaint.Api.Bcf.Generated;
using Gaeco.BcfMaint.Domain.Graph;
using Gaeco.BcfMaint.Domain.Models;
using Gaeco.BcfMaint.Domain.Repositories;
using Gaeco.UseCase.Projection;
using Microsoft.EntityFrameworkCore;

namespace Gaeco.BcfMaint.Api.Services;

/// <summary>
/// BCF projects (3.1) and project extensions (3.1.4, BR-06, BR-14). Project creation is not part of
/// the API since BCF 1.0: the server keeps exactly one project per platform building and assigned use
/// case, named after both, since a BCF client knows no use cases. The projects of use cases not assigned
/// to bcfMaint are not listed.
/// </summary>
public sealed class ProjectService(
    BcfContext context,
    IProjectionRepository projection,
    AssignedUseCases useCases,
    IUseCaseCatalog catalog,
    GraphVocabulary graph,
    ILogger<ProjectService> logger)
{
    /// <summary>Snippet types offered in the extensions (BIM snippets, 3.2.6).</summary>
    public static readonly IReadOnlyList<string> SnippetTypes = ["IfcCostSchedule", "IfcWorkSchedule", "IfcTask", "ifc", "ifcXML", "json"];

    /// <summary>
    /// Creates the missing projects of the assigned use cases and renames changed ones: per use case one
    /// per IBPDI building, or per IfcBuilding when the use case has no IBPDI buildings.
    /// </summary>
    public async Task<int> SyncWithBuildingsAsync(CancellationToken cancellationToken)
    {
        var assigned = useCases.All.ToList();
        var names = (await catalog.GetUseCasesAsync(assigned, cancellationToken)).ToDictionary(u => u.UseCaseId, u => u.Name);
        var created = 0;
        foreach (var useCase in assigned)
            created += await SyncWithBuildingsAsync(useCase, names.GetValueOrDefault(useCase) ?? useCase.ToString("D"), cancellationToken);

        if (context.Db.ChangeTracker.HasChanges())
        {
            await context.Db.SaveChangesAsync(cancellationToken);
            if (created > 0)
                logger.LogInformation("Created {Count} BCF project(s) for new buildings.", created);
        }

        return created;
    }

    private async Task<int> SyncWithBuildingsAsync(Guid useCase, string useCaseName, CancellationToken cancellationToken)
    {
        var buildings = await projection.GetNodesByClassificationAsync(useCase, graph.BuildingClasses, cancellationToken);
        if (buildings.Count == 0)
            buildings = await projection.GetNodesByClassificationAsync(useCase, [graph.IfcBuildingClass], cancellationToken);

        var existing = await context.Db.Projects.Where(p => p.UseCaseId == useCase).ToDictionaryAsync(p => p.BuildingNodeId, cancellationToken);
        var created = 0;
        foreach (var building in buildings)
        {
            var name = $"{building.Name ?? $"Gebäude {building.Id.ToString()[..8]}"} ({useCaseName})";
            if (existing.TryGetValue(building.Id, out var project))
            {
                if (project.Name != name && project.ModifiedAt is null)
                    project.Name = name;
                continue;
            }

            context.Db.Projects.Add(new BcfProject
            {
                Id = Guid.NewGuid(),
                UseCaseId = useCase,
                BuildingNodeId = building.Id,
                Name = name,
                IdPrefix = context.Options.IdPrefix,
                CreatedAt = context.Now,
            });
            created++;
        }

        return created;
    }

    /// <summary>The projects of the assigned use cases, or of <paramref name="useCase"/> alone.</summary>
    public async Task<IReadOnlyList<Project_GET>> ListAsync(bool includeAuthorization, Guid? useCase, CancellationToken cancellationToken)
    {
        useCases.RequireListed();
        await SyncWithBuildingsAsync(cancellationToken);
        List<Guid> assigned = useCase is not { } one ? [.. useCases.All] : useCases.Contains(one) ? [one] : [];
        var projects = await context.Db.Projects.AsNoTracking()
            .Where(p => assigned.Contains(p.UseCaseId))
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);
        return [.. projects.Select(p => ToDto(p, includeAuthorization))];
    }

    public async Task<Project_GET> GetAsync(string projectId, bool includeAuthorization, CancellationToken cancellationToken) =>
        ToDto(await context.ProjectAsync(projectId, cancellationToken), includeAuthorization);

    public async Task<Project_GET> UpdateAsync(string projectId, Project_PUT body, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        context.RequireProject(BcfActions.Update);
        if (string.IsNullOrWhiteSpace(body?.Name))
            throw BcfException.BadRequest("name is required.");
        project.Name = body.Name.Trim();
        project.ModifiedAt = context.Now;
        await context.Db.SaveChangesAsync(cancellationToken);
        return ToDto(project, includeAuthorization: false);
    }

    public async Task<Extensions_GET> ExtensionsAsync(string projectId, CancellationToken cancellationToken)
    {
        var project = await context.ProjectAsync(projectId, cancellationToken);
        var extensions = context.Catalog.Extensions;
        return new Extensions_GET
        {
            Topic_type = [.. extensions.TopicType.Labels],
            Topic_status = [.. AllowedStatusLabels()],
            Topic_label = [.. extensions.TopicLabel.Labels],
            Snippet_type = [.. SnippetTypes],
            Priority = [.. extensions.Priority.Labels],
            Users = [.. await UsersAsync(project, cancellationToken)],
            Stage = [.. extensions.Stage.Labels],
            Project_actions = Actions<Project_actions, Anonymous>(context.Role.ProjectActions),
            Topic_actions = Actions<Topic_actions, Anonymous2>(context.Role.TopicActions),
            Comment_actions = Actions<Comment_actions, Anonymous3>(context.Role.CommentActions),
        };
    }

    /// <summary>The project-wide default of topic_status: the statuses the role may set (3.1.5, 1.2.2).</summary>
    private IEnumerable<string> AllowedStatusLabels()
    {
        var statuses = context.Catalog.Extensions.TopicStatus.Items;
        var allowed = context.Role.Statuses.ToHashSet();
        return statuses.Where(s => s.Initial || allowed.Contains(s.Code)).Select(s => s.Label);
    }

    private async Task<IEnumerable<string>> UsersAsync(BcfProject project, CancellationToken cancellationToken)
    {
        var topics = context.Db.Topics.Where(t => t.ProjectId == project.Id);
        var authors = await topics.Select(t => t.CreationAuthor).Distinct().ToListAsync(cancellationToken);
        var assignees = await topics.Where(t => t.AssignedTo != null).Select(t => t.AssignedTo!).Distinct().ToListAsync(cancellationToken);
        return authors.Concat(assignees).Concat(context.Options.Users).Append(context.User.Id)
            .Where(u => !string.IsNullOrWhiteSpace(u) && u != "anonymous")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
    }

    private Project_GET ToDto(BcfProject project, bool includeAuthorization) => new()
    {
        Project_id = project.Id.ToString("D"),
        Name = project.Name,
        Authorization = includeAuthorization
            ? new Authorization { Project_actions = Actions<Project_actions, Anonymous>(context.Role.ProjectActions) }
            : null,
    };

    /// <summary>Maps action names to the generated enum collections (unknown names are skipped).</summary>
    public static TCollection Actions<TCollection, TEnum>(IEnumerable<string> names)
        where TCollection : System.Collections.ObjectModel.Collection<TEnum>, new()
        where TEnum : struct, Enum
    {
        var collection = new TCollection();
        foreach (var name in names)
        {
            var value = Enum.GetValues<TEnum>().FirstOrDefault(v => string.Equals(v.ToString(), name, StringComparison.OrdinalIgnoreCase));
            if (string.Equals(value.ToString(), name, StringComparison.OrdinalIgnoreCase))
                collection.Add(value);
        }

        return collection;
    }
}
