# CI off GitHub-hosted runners — research (2026-12-23)

Source: researcher agent, GitHub and Azure docs read 2026-12-23. Prices are list prices, East US. Items marked (unverified) were not confirmed.

## Decided by the owner

Get off GitHub-hosted runners; make the repo private; treat this as a priority phase. Cost target: far below the earlier $3,500/month estimate.

## What going private changes (personal account)

- Needs GitHub Pro for the master ruleset (required checks `Router`, `Client lint`) on a private repo.
- Environments `production` and `external-spa-prod` lose required reviewers and the wait timer on a private repo below Enterprise. The production approval gate needs a replacement before the switch.
- Free secret scanning and push protection end.
- Private hosted runners are 2 vCPU / 8 GB (public: 4 / 16), so staying hosted while private is slower as well as billed.
- Hosted price: Linux $0.006/min, Windows $0.010/min. Included: $12 (Free) or $18 (Pro) a month.
- Self-hosted runners: no per-minute charge. The $0.002/min charge announced for 2026-03-01 was postponed with no new date.

## Measured load

- Last 7 days: about 4,800 runner-minutes a day; busy days 10,000 to 11,000. (Estimate from a sample of 452 of 1,401 runs, about ±25%.) The 23,000/day figure comes from one project note.
- At private hosted rates that is roughly $900/month.
- Top consumers, 7 days: `ci-router` with both tiers ~17,600 min; `ci-standalone-checks` ~6,000; `office-addins-tests` ~4,100; `nightly-health` ~2,600; `client-tests` ~960.
- Labels in use: `ubuntu-latest` (98 job definitions), `windows-latest` (9). 31 workflow files.

## Options on Azure (repo-level runners work on a personal account)

| Option | Setup | Monthly cost |
|---|---|---|
| One reserved D16ads_v5 (16 vCPU / 64 GiB, 4 runners) + Spot burst | Medium | about $355 + burst, at measured load |
| Persistent VMs, several runners each | Low | 4 VMs: $2,400 pay-as-you-go, $1,420 1-year reserved (sized for 23k/day) |
| Ephemeral VMs / scale set with a scaling script | Medium | about $715 Spot at 23k/day |
| Actions Runner Controller on AKS | High | node cost + ~$150 system node (unverified) |
| Container Apps jobs + KEDA | Medium | $2,500 to $5,000; no Docker, 8 GiB disk. Not recommended |

Add disk (~$38) and outbound networking (NAT gateway ~$33 + data, unverified). Check vCPU and Spot quota. A Spot eviction fails the running job.

## Security rules

- Private first: GitHub says self-hosted runners should almost never serve a public repo.
- Fork PR workflows, write tokens and secrets to forks stay off.
- Prefer ephemeral (`--ephemeral` / JIT) runners on a fresh machine; persistent runners let one job poison the next.
- Run non-root. The CI VMs get no managed identity with rights. Deploy jobs keep OIDC and run on separate runners or stay hosted.

## Speed

- Gains: local NuGet / npm / Docker caches, preinstalled tools, more cores. Queue time today: median 7 s, p90 about 4 min.
- Pitfalls: leftover MSBuild / compiler servers, port clashes, full disks, tool drift from `ubuntu-latest`. Set `DOTNET_INSTALL_DIR` explicitly for `setup-dotnet`.
- No speed-up factor was measured: benchmark one VM first.

## Alternatives considered

- Azure Pipelines: one free self-hosted parallel job, $15/month each extra. Cost: rewrite 31 workflows.
- Local pre-push checks posting a commit status: free but self-attested and competes with sessions for the dev machine.
- Third-party managed runners: code runs on their machines; not priced.
- Run less (full suite only when a PR is ready; affected shards only): cheapest first step and combines with self-hosting.

## Suggested order

1. Cut minutes (run less).
2. Choose the replacement for the production approval gate.
3. One VM benchmark with Linux CI jobs while the repo is still public is NOT safe: build the runner, then go private (Pro), then attach it.
4. Move Linux CI (`ci-router` tiers, `ci-standalone-checks`, `office-addins-tests`) first; leave Windows jobs and deploys hosted.
