using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Reeve.Workloads.Abstractions.Providers;
using Reeve.Workloads.Providers.Kubernetes;

namespace Reeve.Workloads.Tests.Shared;

internal sealed class RefusingCluster
{
    public static readonly Guid Instance = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private const string InstanceLabel = "reeve-iot.dev/workload-instance";

    public RefusingCluster()
    {
        var apps = Substitute.For<IAppsV1Operations>();
        apps.ListNamespacedDeploymentWithHttpMessagesAsync(
                Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<int?>(),
                Arg.Any<bool?>(), Arg.Any<bool?>(),
                Arg.Any<IReadOnlyDictionary<string, IReadOnlyList<string>>>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Response(new V1DeploymentList { Items = Deployments })));
        apps.ListNamespacedDaemonSetWithHttpMessagesAsync(
                Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<int?>(),
                Arg.Any<bool?>(), Arg.Any<bool?>(),
                Arg.Any<IReadOnlyDictionary<string, IReadOnlyList<string>>>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Response(new V1DaemonSetList { Items = new List<V1DaemonSet>() })));
        apps.ListNamespacedReplicaSetWithHttpMessagesAsync(
                Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<int?>(),
                Arg.Any<bool?>(), Arg.Any<bool?>(),
                Arg.Any<IReadOnlyDictionary<string, IReadOnlyList<string>>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                ReplicaSetLists++;
                return ReplicaSetListStatus is { } refused
                    ? throw new HttpOperationException
                    {
                        Response = new HttpResponseMessageWrapper(new HttpResponseMessage(refused), string.Empty),
                    }
                    : Task.FromResult(Response(new V1ReplicaSetList { Items = Selected(call.ArgAt<string>(4)) }));
            });
        var core = Substitute.For<ICoreV1Operations>();
        core.ListNamespacedPodWithHttpMessagesAsync(
                Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<bool?>(), Arg.Any<string>(), Arg.Any<int?>(),
                Arg.Any<bool?>(), Arg.Any<bool?>(),
                Arg.Any<IReadOnlyDictionary<string, IReadOnlyList<string>>>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult(Response(new V1PodList { Items = Pods })));
        Api = Substitute.For<IKubernetes>();
        Api.AppsV1.Returns(apps);
        Api.CoreV1.Returns(core);
    }

    public IKubernetes Api { get; }

    public List<V1Deployment> Deployments { get; } = [];

    public List<V1ReplicaSet> ReplicaSets { get; } = [];

    public List<V1Pod> Pods { get; } = [];

    public HttpStatusCode? ReplicaSetListStatus { get; set; }

    public int ReplicaSetLists { get; private set; }

    public V1Deployment Deploy(string image, string copiedRefusal, Guid? instance = null)
    {
        var id = instance ?? Instance;
        var deployment = new V1Deployment
        {
            Metadata = new V1ObjectMeta { Name = Name(id), Uid = Uid(id), Generation = 2, Labels = Labels(id) },
            Spec = new V1DeploymentSpec { Replicas = 1, Template = Template(image, id) },
            Status = new V1DeploymentStatus
            {
                ObservedGeneration = 2,
                Conditions = new List<V1DeploymentCondition>
                {
                    new() { Type = "ReplicaFailure", Status = "True", Reason = "FailedCreate", Message = copiedRefusal },
                },
            },
        };
        Deployments.Add(deployment);
        return deployment;
    }

    public void AddReplicaSet(
        string image, string? refusal, Guid? instance = null, string? owner = null, string reason = "FailedCreate")
    {
        var id = instance ?? Instance;
        ReplicaSets.Add(new V1ReplicaSet
        {
            Metadata = new V1ObjectMeta
            {
                Name = Name(id) + "-" + ReplicaSets.Count,
                Labels = Labels(id),
                OwnerReferences = new List<V1OwnerReference>
                {
                    new() { ApiVersion = "apps/v1", Kind = "Deployment", Name = Name(id), Uid = owner ?? Uid(id) },
                },
            },
            Spec = new V1ReplicaSetSpec { Replicas = 1, Template = Template(image, id, "abc123") },
            Status = new V1ReplicaSetStatus
            {
                Conditions = refusal is null
                    ? null
                    : new List<V1ReplicaSetCondition>
                    {
                        new() { Type = "ReplicaFailure", Status = "True", Reason = reason, Message = refusal },
                    },
            },
        });
    }

    public void StartPod(Guid? instance = null) => Pods.Add(new V1Pod
    {
        Metadata = new V1ObjectMeta { Name = Name(instance ?? Instance) + "-pod", Labels = Labels(instance ?? Instance) },
        Status = new V1PodStatus { Phase = "Running" },
    });

    public void Accept()
    {
        StartPod();
        var status = Deployments[0].Status;
        status.ReadyReplicas = 1;
        status.UpdatedReplicas = 1;
        status.Replicas = 1;
        status.Conditions.Clear();
    }

    public async Task<WorkloadStatus> ReadStatusAsync()
        => KubernetesStatusMapper.Map(await Client().ReadWorkloadAsync(Api, "reeve", Labels(Instance), CancellationToken.None));

    public async Task<IReadOnlyDictionary<Guid, WorkloadStatus>> ReadStatusesAsync(params Guid[] instances)
        => (await Client().ReadWorkloadsAsync(Api, "reeve", instances, CancellationToken.None))
            .ToDictionary(raw => raw.Key, raw => KubernetesStatusMapper.Map(raw.Value));

    private static KubernetesObjectClient Client() => new(NullLogger<KubernetesObjectClient>.Instance);

    private List<V1ReplicaSet> Selected(string labelSelector)
        => ReplicaSets
            .Where(rs => labelSelector == InstanceLabel + "=" + rs.Metadata.Labels[InstanceLabel])
            .ToList();

    private static string Name(Guid instance) => "zwave-" + instance.ToString("N")[..8];

    private static string Uid(Guid instance) => "uid-" + Name(instance);

    private static Dictionary<string, string> Labels(Guid instance) => new() { [InstanceLabel] = instance.ToString("D") };

    private static HttpOperationResponse<T> Response<T>(T body) =>
        new() { Body = body, Response = new HttpResponseMessage(HttpStatusCode.OK) };

    private static V1PodTemplateSpec Template(string image, Guid instance, string? hash = null)
    {
        var labels = Labels(instance);
        if (hash is not null)
        {
            labels["pod-template-hash"] = hash;
        }

        return new V1PodTemplateSpec
        {
            Metadata = new V1ObjectMeta { Labels = labels },
            Spec = new V1PodSpec
            {
                Containers = new List<V1Container>
                {
                    new()
                    {
                        Name = "zwave",
                        Image = image,
                        Resources = new V1ResourceRequirements
                        {
                            Limits = new Dictionary<string, ResourceQuantity> { ["memory"] = new("256Mi") },
                        },
                    },
                },
            },
        };
    }
}
