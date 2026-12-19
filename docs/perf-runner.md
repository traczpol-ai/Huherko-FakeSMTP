# Dedicated runner for heavy tests

Load, stress, spike, soak, volume, chaos and resource-limit tests are never run on GitHub-hosted (shared) runners. The workflows
`qa-performance.yml` and `qa-campaign.yml` target a self-hosted runner with the labels `self-hosted, linux, x64, perf`.
**No such runner is registered in this repository today**, so those workflows are ready but have not been run; the numbers in
the reports come from the stage 7 run in a sandbox with the same CPU and RAM (4 CPUs, 15.7 GB) and from the light checks that
run daily on hosted runners (not comparable with the dedicated runner).

## Requirements for the machine

| Item | Requirement |
|---|---|
| Hardware | fixed, dedicated: 4 vCPU, 16 GB RAM, 50 GB SSD; nothing else running (load generators share the host with the server) |
| Isolation | a VM or container host used only for this runner; **no production data, no credentials, no VPN into internal networks, no cloud instance profile** |
| Network | outbound only to `github.com`, `api.github.com`, `*.actions.githubusercontent.com`, `objects.githubusercontent.com`, `*.blob.core.windows.net` (artifacts), `registry.npmjs.org`, `api.nuget.org`, `pypi.org`, `files.pythonhosted.org`, `builds.dotnet.microsoft.com`; no inbound; no access to private address ranges. The tests talk only to `127.0.0.1` |
| User | an unprivileged account that owns nothing but the runner directory; no sudo; `systemd-run --user` for the CPU/memory budget (`CPUQuota=400%`, `MemoryMax=8G`) |
| Registration | ephemeral (`--ephemeral`): one job, then the runner removes itself and the VM is recreated from the image; repository-level runner, restricted to this repository, never exposed to workflows from forks (`Settings > Actions > General > Fork pull request workflows: require approval`) |
| Workflows | the heavy workflows run only on `workflow_dispatch` and `schedule` (never `pull_request`), so code from a pull request is never executed on the runner |

## Setup (outline)

```bash
# on the clean VM, as the unprivileged user 'runner'
mkdir actions-runner && cd actions-runner
curl -L -o r.tar.gz https://github.com/actions/runner/releases/download/<version>/actions-runner-linux-x64-<version>.tar.gz
tar xzf r.tar.gz
./config.sh --url https://github.com/<owner>/<repo> --token <registration token> --labels self-hosted,linux,x64,perf --ephemeral --unattended
./run.sh
```

Firewall (nftables example): allow established traffic and the hosts above on 443, drop everything else outbound and all inbound.
The registration token comes from `Settings > Actions > Runners > New self-hosted runner`; it needs repository admin rights, which
this automation does not have, so it has to be done by the repository owner.

## Comparing results

`tools/qa/history.py compare` compares a run only with an earlier run from the same CPU count, RAM and runner label. Anything else
is reported as `NOT COMPARABLE`. The tolerance is 25 % (p95/p99 latency up, throughput down); any lost or duplicated message is a
regression regardless of tolerance.
