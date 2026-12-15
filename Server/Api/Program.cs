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
using Gaeco.BcfMaint.Api.Bcf.Controllers;
using Gaeco.BcfMaint.Api.Consumers;
using Gaeco.BcfMaint.Api.Extensions;
using Gaeco.BcfMaint.Api.Hubs;
using Gaeco.BcfMaint.Api.Messaging;
using Gaeco.BcfMaint.Api.Options;
using Gaeco.BcfMaint.Api.Services;
using Gaeco.BcfMaint.Api.Storage;
using Gaeco.BcfMaint.Domain.Bcf;
using Gaeco.BcfMaint.Domain.Graph;
using Gaeco.BcfMaint.Domain.Repositories;
using Gaeco.BcfMaint.Infrastructure;
using Gaeco.BcfMaint.Infrastructure.Repositories;
using Gaeco.Graph.Projection;
using Gaeco.UseCase.Projection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

builder.Host.UseSerilog((context, logger) => logger
    .ReadFrom.Configuration(context.Configuration)
    .Enrich.FromLogContext()
    .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"));

builder.Services.AddBcfMaint(builder.Configuration, builder.Environment);

var app = builder.Build();

var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedProto };
forwarded.KnownIPNetworks.Clear();
forwarded.KnownProxies.Clear();
app.UseForwardedHeaders(forwarded);

// Snapshots, documents and BIM snippets come from uploads: browsers must not guess a type of their own.
app.Use((http, next) =>
{
    http.Response.Headers.XContentTypeOptions = "nosniff";
    return next(http);
});

app.UseSerilogRequestLogging();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
// Unauthenticated by design, see ProgressHub.
app.MapHub<ProgressHub>("/hubs/progress").AllowAnonymous();
app.MapHealthChecks("/health").AllowAnonymous();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BcfMaintDbContext>();
    if (db.Database.IsRelational() && !app.Environment.IsEnvironment("Testing"))
        await db.Database.MigrateAsync();
    else
        await db.Database.EnsureCreatedAsync();

    if (!app.Environment.IsEnvironment("Testing"))
    {
        try
        {
            await scope.ServiceProvider.GetRequiredService<IObjectStorage>().EnsureBucketAsync();
        }
        catch (Exception exception)
        {
            app.Logger.LogWarning(exception, "gaeco-s3 bucket check failed; uploads will fail until the storage is reachable.");
        }
    }
}

await app.RunAsync();

public partial class Program;

namespace Gaeco.BcfMaint.Api.Extensions
{
    public static class BcfMaintRegistration
    {
        /// <summary>Every service of bcfMaint; tests replace storage, sender and the database.</summary>
        public static IServiceCollection AddBcfMaint(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
        {
            services.AddOptions<PostgresOptions>().Bind(configuration.GetSection(PostgresOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
            services.AddOptions<KeycloakOptions>()
                .Bind(configuration.GetSection(KeycloakOptions.SectionName))
                .Configure(options => options.ClientId = configuration[KafkaOptions.ClientIdVariable])
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddOptions<KafkaOptions>()
                .Bind(configuration.GetSection(KafkaOptions.SectionName))
                .Configure(options => options.WithClient(configuration))
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddOptions<ObjectStorageOptions>().Bind(configuration.GetSection(ObjectStorageOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
            services.AddOptions<BcfOptions>().Bind(configuration.GetSection(BcfOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();

            var graph = new GraphVocabulary();
            configuration.GetSection(GraphVocabulary.SectionName).Bind(graph);
            services.AddSingleton(graph);

            var maintenance = new MaintenanceVocabulary();
            configuration.GetSection(MaintenanceVocabulary.SectionName).Bind(maintenance);
            services.AddSingleton(maintenance);
            services.AddSingleton<MaintenanceGraphPlanner>();

            var catalog = BcfCatalog.Load();
            services.AddSingleton(catalog);
            services.AddSingleton<TopicWorkflow>();

            services.AddSingleton(TimeProvider.System);
            services.AddHttpContextAccessor();
            services.AddPostgres();

            services.AddScoped<IProjectionRepository, ProjectionRepository>();
            services.AddScoped<ICheckpointRepository, CheckpointRepository>();
            services.AddScoped<IIfcFileRepository, IfcFileRepository>();

            services.AddSingleton<IObjectStorage, S3ObjectStorage>();
            // The outbox: written with the BCF change, sent as change batches into the inbox when committed.
            services.AddSingleton<OutboxSignal>();
            services.AddSingleton<IOutboxNotifier>(provider => provider.GetRequiredService<OutboxSignal>());
            services.AddSingleton<InboxProducer>();
            services.AddSingleton<IGraphChangeSender>(provider => provider.GetRequiredService<InboxProducer>());
            services.AddScoped<OutboxWriter>();
            services.AddScoped<ICurrentUser, CurrentUser>();
            services.AddScoped<PublicUrls>();
            services.AddScoped<BcfContext>();
            services.AddScoped<GraphLinkService>();
            services.AddScoped<ProjectService>();
            services.AddScoped<TopicService>();
            services.AddScoped<CommentService>();
            services.AddScoped<ViewpointService>();
            services.AddScoped<DocumentService>();
            services.AddScoped<FilesInformationService>();
            services.AddScoped<EventService>();
            services.AddScoped<BcfXmlService>();
            services.AddScoped<ProjectionService>();
            services.AddScoped<BcfErrorFilter>();

            // The graphs of the use cases assigned to bcfMaint in PlatformConfig: their state topics, which the
            // client may read, read by Gaeco.Graph.Projection into this database.
            var kafka = configuration.GetSection(KafkaOptions.SectionName).Get<KafkaOptions>()?.WithClient(configuration) ?? new KafkaOptions();
            services.AddGraphProjection<BcfMaintDbContext>(o =>
            {
                o.ConsumerGroup = kafka.ConsumerGroup("graph");
                o.BootstrapServers = kafka.Address;
                o.ConfigureKafka = kafka.ApplyLogin;
            });
            services.AddSingleton<AssignedUseCases>();

            // The names of the use cases, for the selection in the app.
            services.AddUseCaseProjection<BcfMaintDbContext>(o =>
            {
                o.ConsumerGroup = kafka.ConsumerGroup("usecase");
                o.BootstrapServers = kafka.Address;
                o.ConfigureKafka = kafka.ApplyLogin;
            });

            if (configuration.GetValue("Kafka:ConsumerEnabled", true))
            {
                // Registered once as itself, so the status endpoint can read its partition positions.
                services.AddSingleton<IfcFileConsumer>();
                services.AddHostedService(provider => provider.GetRequiredService<IfcFileConsumer>());
            }


            services.AddSingleton<OutboxDispatcher>();
            services.AddUseCaseDataOwner<HeldOutboxGroups>();
            if (configuration.GetValue("Kafka:OutboxDispatcherEnabled", true))
            {
                services.AddHostedService<InboxProducerStart>();
                services.AddHostedService(provider => provider.GetRequiredService<OutboxDispatcher>());
            }

            services.AddControllers(options => options.Conventions.Add(new RemoveDynamicClientRegistration()))
                .AddJsonOptions(options => BcfJson.Configure(options.JsonSerializerOptions));

            // CORS per Foundation 1.4: any origin, the Authorization header, the BCF methods.
            services.AddCors(options => options.AddDefaultPolicy(policy => policy
                .AllowAnyOrigin()
                .WithHeaders("Authorization", "Content-Type", "Accept", "X-Requested-With")
                .WithMethods("GET", "POST", "PUT", "DELETE", "OPTIONS")));

            // Progress: how far the graph is read and the graph changes are sent, for the clients' snackbar.
            services.AddSignalR();
            services.AddSingleton<ConsumptionProgress>();
            services.AddHostedService<ProgressBroadcastWorker>();

            services.AddKeycloakAuthentication(environment, configuration.GetValue("Keycloak:RequireAuthentication", true));
            services.AddHealthChecks();
            return services;
        }
    }
}
