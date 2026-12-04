# Host D-Bus and AppArmor

A workload that declares `privileges.hostDbus` talks to a service on the host's system bus, such as BlueZ. On a host
whose system bus enforces AppArmor D-Bus mediation, it runs under an AppArmor profile that Reeve generates and the
operator loads. This page explains what the profile allows, how to load it, and how to recognise a missing step.

## Why the workload needs its own profile

Docker and containerd run every container that is not privileged under their default AppArmor profile
(`docker-default`, or `cri-containerd.apparmor.d` on Kubernetes). Those profiles have no D-Bus rules. A system bus
built with AppArmor support, as on Ubuntu and Debian, asks AppArmor about every message, so it refuses every message
from such a container, starting with `Hello`. The kernel audit log shows a line like:

```text
apparmor="DENIED" operation="dbus_method_call" bus="system" path="/org/freedesktop/DBus" interface="org.freedesktop.DBus" member="Hello" ... label="docker-default"
```

and the client reports that the peer closed the connection or that the sender is not authorized.

Running the container unconfined would make D-Bus work, but it would also drop the default profile's file, mount,
`/proc` and `/sys` confinement. Reeve does not render that, and the Kubernetes patch revalidator refuses it. A
`hostDbus` workload instead runs under a profile that keeps the default rules and adds only the D-Bus access the
workload declared.

## What the profile allows

A `hostDbus` workload names the services it calls in its `hostRequirements`, as entries of kind `dbus-service` whose
`name` is the service's well-known bus name:

```json
"privileges": { "hostDbus": true },
"hostRequirements": [
  { "kind": "dbus-service", "name": "org.bluez", "description": "The host runs bluetoothd." }
]
```

The profile is named after those names: `reeve-dbus-v1-` followed by the distinct names in ordinal order, joined with
`+`, for example `reeve-dbus-v1-org.bluez`. Workloads that call the same services share one profile. The `v1` is the
generation of the rules: if a release changes them, the name changes too, so a loaded profile is never silently
different from what the release expects.

The profile holds the rules of the runtime's default profile, plus these D-Bus rules on the system bus:

| Rule | Why |
| --- | --- |
| Send `Hello`, `AddMatch`, `RemoveMatch`, `GetNameOwner`, `NameHasOwner` and `ListNames` to the bus itself | Connecting, subscribing to signals and finding a service. |
| Send any message to each declared name | The calls the workload exists to make. |
| Receive any message | Signals and calls arrive from the sender's unique name (`:1.42`), which a profile cannot tie to a service. |

The bus does not check replies to calls the workload made or received, so no rule covers them. The profile allows
nothing else on the bus: no other service, no name ownership (`RequestName`) and no session bus. Call each service
by its well-known name. A call addressed to a unique name is refused, because only the well-known name is in the
profile.

The profile does not replace the bus's own policy. The files under `/etc/dbus-1/system.d` and
`/usr/share/dbus-1/system.d` still decide which user may call which service, and a workload that runs as a non-root
user usually needs a policy file of its own for the service it calls. The plugin's documentation says what to
install.

### The manifest rules

The parser refuses a `hostDbus` workload with no `dbus-service` requirement
(`DEPLOYMENT_HOST_DBUS_WITHOUT_DBUS_SERVICE`), and a `dbus-service` name that is not a well-known bus name, is the bus's
own name `org.freedesktop.DBus`, or makes the profile name longer than 255 characters
(`DEPLOYMENT_INVALID_DBUS_SERVICE_NAME`). A well-known name has two or more dot-separated elements of letters, digits,
`_` and `-`, none starting with a digit. On a workload without `hostDbus`, a `dbus-service` requirement stays a
description and its name is not checked.

### What each provider renders

| Target | Rendering |
| --- | --- |
| Docker | `HostConfig.SecurityOpt` gains `apparmor=<profile>` next to `no-new-privileges`. |
| Compose artifact | `security_opt` gains `apparmor=<profile>`. |
| Kubernetes | The container's `securityContext.appArmorProfile` is `{type: Localhost, localhostProfile: <profile>}`. The field needs Kubernetes 1.30 or newer. |
| Helm values artifact | `securityContext.appArmorProfile` carries the same two keys. |

A container that runs privileged gets no profile. Docker and containerd run a privileged container unconfined, and a
profile would confine it again. On Docker that is a workload that declares `privileges.privileged`. On Kubernetes it
also covers one that binds a device, because Kubernetes opens a device only from a privileged container.

The Kubernetes patch revalidator accepts `appArmorProfile.type: Localhost` only with the profile the typed spec
renders. A patch that names any other node profile is refused, because a node profile can confine less than the
runtime default, up to running unconfined.

## Consent

The profile adds only what the operator already accepts when installing a `hostDbus` workload: access to the host's
system bus. The requirements a host shows before an install, a parameter edit or an update carry the declared names
in `WorkloadPrivilegeRequirements.DbusDestinations`. A name that an update adds is an escalation and needs a new
decision, like a new device or host path. Show the names in the consent screen, worded as the host services the
workload may call.

## Loading the profile

The `apparmor` artifact (format id `apparmor`, rendered by `IWorkloadArtifactService` like the Compose and Kubernetes
artifacts) holds the profile text of a workload. `HostDbusAppArmorProfile.Render` produces the same text from the
names. The Docker and Kubernetes preflight checks (`docker-hostdbus-apparmor`, `hostdbus-apparmor`) name the profile
a workload needs.

On a Docker host, and on every Kubernetes node the workload can be scheduled on, save the profile under its name and
load it as root:

```bash
sudo cp reeve-dbus-v1-org.bluez /etc/apparmor.d/reeve-dbus-v1-org.bluez
sudo apparmor_parser -r -W /etc/apparmor.d/reeve-dbus-v1-org.bluez
```

`-r` loads or replaces the profile and `-W` caches the compiled policy. The AppArmor service loads every profile in
`/etc/apparmor.d` again at boot. Load the profile before installing the workload. On Kubernetes, set the workload's
`nodeSelector` to the nodes that have it.

Where the profile is missing, the container does not start. Docker refuses to start it, and the Kubernetes pod stays
in `CreateContainerError`. In both cases the runtime's error says that AppArmor could not apply the profile.

When a release changes the profile generation, the workload's profile name changes and its spec hash with it, so the
workload is applied again under the new name. Load the new profile before upgrading, and remove the old one once no
workload uses it with `sudo apparmor_parser -R /etc/apparmor.d/<old name>`, then delete the file.

## Hosts and nodes without AppArmor

Docker ignores the `apparmor=` option on a host where AppArmor is not enabled, so nothing needs to be loaded there.

The kubelet refuses a pod that names an AppArmor profile on a node where AppArmor is not enabled, with the message
`Cannot enforce AppArmor: AppArmor is not enabled on the host`. For a workload that runs on such nodes, set its
reserved parameter `security.hostDbusAppArmor` to `false`. The container then runs under the runtime's default
profile, which on a node without AppArmor confines nothing, and its D-Bus calls are judged by the bus policy alone.

`security.hostDbusAppArmor` is a Boolean reserved parameter that every `hostDbus` workload gets. It is on by default,
and a manifest cannot change that default. Turning it off never widens what the workload may do: without the profile
it runs under the runtime's default, which allows no D-Bus at all where the bus mediates D-Bus with AppArmor.
