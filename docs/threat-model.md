# Threat model

What the dashboard and its deploy pipeline protect, from whom, and which risks are accepted on purpose. Specific addresses, hostnames and the state of individual gaps are kept out of this public copy.

## What's worth protecting

| Asset | Why it matters |
|-------|----------------|
| The home network (DNS, VPN, file and media services) | The dashboard sits on the same host and can reach all of it. |
| Credentials the app holds | A Pi-hole app password, a wg-easy metrics token, the ntfy topic. |
| The host itself | An always-on PC that runs DNS, the VPN and the dashboard. Whatever deploys to it runs code there. |
| The deploy pipeline | A push to `main` turns into a running container without anyone typing a command. |
| Trust in the alerts | A missed or fake "all OK" is worse than no dashboard. |

## Who or what could attack it

1. **Someone on the internet.** Nothing except the VPN is reachable from the internet. The dashboard isn't exposed.
2. **A compromised or untrusted device on the LAN** (an IoT device, a guest's phone).
3. **A leaked GitHub token or a compromised GitHub account.** Anyone with push access can change what gets deployed.
4. **A malicious or careless change**, including one written by an AI coding agent.
5. **Anyone who learns the ntfy topic** on the public ntfy.sh server.
6. **A supply-chain problem:** a compromised base image, NuGet package or GitHub Action.

## Controls, and why each one was chosen

**Exposure**
- The host firewall (ufw) denies inbound by default. The dashboard port is open to the LAN and VPN subnets only, and `install.sh` refuses to start if ufw is off.
- Remote access is through WireGuard only. No admin UI is forwarded to the internet.

**The container**
- It runs non-root on a chiseled .NET image (no shell, no package manager), with a read-only filesystem, all Linux capabilities dropped and `no-new-privileges` set. Code that breaks out of the app still has very little to work with.
- It holds no SSH keys and no root access. Checks that need root (disk errors, firewall state) run on the host and write a text file, which is mounted read-only.

**Credentials**
- wg-easy is read through its read-only metrics token, not the admin login.
- Pi-hole has no read-only API role, so the app uses an app password (not the web login) and only calls read endpoints. The password lives in an untracked `.env` file.
- Each secret is set per deployment and never committed. The repo was checked for leaks before it went public, and every agent change is reviewed for them before push.

**The deploy pipeline**
- The host pulls changes. GitHub never connects in.
- A commit deploys only after its CI job (tests, image build, a smoke test of the hardened container) has passed on GitHub's runners.
- The build uses a clean export of that exact commit, owned by root, so a modified working copy on the host can't slip code in. The only files copied from the working copy are the untracked site config and `.env`.
- **Infrastructure changes need a human.** If a commit touches the Dockerfile, `.dockerignore` or `deploy/compose.yaml`, nothing deploys until it is approved: in the GitHub app (a protected environment with a required reviewer) or locally with `sudo`. These files decide how much power the container has, so they get a person in the loop. The host's token can't change the CI workflows at all. Plain app code deploys automatically.
- The token on the host is fine-grained and limited to a few repositories. It can't edit workflows or approve deployments, so code running on the host can't approve its own infrastructure change.
- Branch protection was considered and left out. With one maintainer, it's a speed bump the same account can remove, so the gate is enforced where the token has no power: GitHub environments and root on the host.

**AI agents**
- Agents work as an ordinary user, with no `sudo`, no Docker group and no permission-bypass modes. Anything outside the normal set needs a human to approve it at the prompt.
- Every agent change is reviewed before push by a separate agent, briefed to look for bugs, security problems and leaked details. Findings are fixed first.

**Alerts**
- A state change has to hold for two checks before a push goes out. This cuts noise, and it means a one-off blip can't fake a recovery.
- Liveness (`/healthz`) is separate from network health, so a broken Pi-hole never gets the dashboard restarted.

**Supply chain**
- Base images come from Microsoft's official registry. CI runs the tests and the container on every push.

## Accepted risks

| Risk | Why it's accepted | What would change it |
|------|-------------------|----------------------|
| The container uses **host networking**, so if the app were compromised it could reach LAN services. | ufw blocks container subnets from host services, and the dashboard needs to reach them. The container's other limits still apply. | Move to a bridge network with specific firewall exceptions. |
| **App code deploys without a human.** A stolen token could push code that runs in the container. | Speed for the common case. The token is narrow, the container is locked down, and infrastructure changes still need approval. | Require approval for all deploys, or sign commits and verify them before deploying. |
| The **Pi-hole credential can write**, not just read. | Pi-hole offers nothing narrower. | A read-only role, if Pi-hole adds one. |
| **Public ntfy server:** anyone who knows the topic can read the alerts. | The topic is long, random and secret. Alerts only say which service changed state. | Self-host ntfy with access control. |
| Base images are pinned by tag, not digest, and the host reuses its cached copy of the tag. | Official images; CI pulls them fresh on every push. | Pull on every deploy, or pin by digest with automated update PRs. |
| **No login on the dashboard.** Any device on the LAN or VPN can view it. | It's a read-only status page with no actions and no secrets in the output. | Add authentication if it ever gets actions. |
| **One maintainer account.** If it's compromised, it can push code and approve infrastructure deploys in GitHub. | A second reviewer isn't possible for a personal project. The account uses two-factor authentication. | Approving locally with `sudo` doesn't depend on GitHub, so it could be made the only approval path. |

## Out of scope

Physical access to the house, a compromised router, and attacks on GitHub or Microsoft's registries themselves.
