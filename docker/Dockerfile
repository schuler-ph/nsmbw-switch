# Build environment for the Nintendo Switch version of New Super Mario Bros. Wii.
#
# Only tools, all at pinned versions: devkitPro's devkitA64 image (devkitA64 r29.2, libnx 4.12.0,
# deko3d 0.5.0, switch-mesa 20.1.0, switch-tools 1.13.1, CMake, Ninja, git, Python 3.11), the
# Debian packages the graphics dependencies need, the .NET 8 SDK for the translator, and nodtool for
# compressed disc images (.rvz, .wia).
# No game data and nothing derived from it is ever part of this image: build.sh mounts the
# extracted game read-only at run time and keeps all results in volumes and the output folder.
#
# Built by ../build.sh; by hand: docker build -t nsmbw-switch-build docker
FROM devkitpro/devkita64:20260219

# Debian 12 (bookworm) packages for libuam (meson, bison, flex) and Mesa's generators (mako).
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        meson=1.0.1-5 \
        bison=2:3.8.2+dfsg-1+b1 \
        flex=2.6.4-8.2 \
        python3-mako=1.2.4+ds-1 \
    && rm -rf /var/lib/apt/lists/*

# .NET 8 SDK from Microsoft's release archive, checked against the SHA-512 from releases.json.
ARG DOTNET_SDK_VERSION=8.0.427
ARG DOTNET_SDK_SHA512=85725692f465f5024b9b42a159a29d9f73e8c57ad9e8bfe1e7028a505d18031d68931e8aa3f9de44145b08170dde897c8a78e1aa18d4219698b6891af7095d39
RUN curl -fsSL -o /tmp/dotnet.tar.gz \
        "https://builds.dotnet.microsoft.com/dotnet/Sdk/${DOTNET_SDK_VERSION}/dotnet-sdk-${DOTNET_SDK_VERSION}-linux-x64.tar.gz" \
    && echo "${DOTNET_SDK_SHA512}  /tmp/dotnet.tar.gz" | sha512sum -c - \
    && mkdir -p /opt/dotnet \
    && tar -xzf /tmp/dotnet.tar.gz -C /opt/dotnet \
    && rm /tmp/dotnet.tar.gz \
    && ln -s /opt/dotnet/dotnet /usr/local/bin/dotnet
ENV DOTNET_ROOT=/opt/dotnet \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1 \
    DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

# nodtool (MIT OR Apache-2.0, https://github.com/encounter/nod), the static Linux x86-64 release
# binary, checked against the SHA-256 GitHub lists for the release asset, with its two license texts
# from the same tag. unpack_game.py finds it through NODTOOL and reads .rvz and .wia images with it.
ARG NODTOOL_VERSION=v2.0.0-alpha.10
ARG NODTOOL_SHA256=f853b83268b9542faf0d28815bc3a23c090ae28ebf397e46f99cbb08122c8307
RUN curl -fsSL -o /usr/local/bin/nodtool \
        "https://github.com/encounter/nod/releases/download/${NODTOOL_VERSION}/nodtool-linux-x86_64" \
    && mkdir -p /usr/local/share/doc/nodtool \
    && curl -fsSL -o /usr/local/share/doc/nodtool/LICENSE-MIT \
        "https://raw.githubusercontent.com/encounter/nod/${NODTOOL_VERSION}/LICENSE-MIT" \
    && curl -fsSL -o /usr/local/share/doc/nodtool/LICENSE-APACHE \
        "https://raw.githubusercontent.com/encounter/nod/${NODTOOL_VERSION}/LICENSE-APACHE" \
    && printf '%s\n' \
        "${NODTOOL_SHA256}  /usr/local/bin/nodtool" \
        "544ffe9befaefa6b59ab1fdde58789069ba7c1b65432bdea273a16b2117909b7  /usr/local/share/doc/nodtool/LICENSE-MIT" \
        "fd363f1eb5135402a2e66f4a6173e6eff06daabe79d150acd7c669d33b985b4e  /usr/local/share/doc/nodtool/LICENSE-APACHE" \
        | sha256sum -c - \
    && chmod 755 /usr/local/bin/nodtool
ENV NODTOOL=/usr/local/bin/nodtool

# The repository is mounted from the host and owned by the calling user, not by the container's.
RUN git config --system safe.directory '*'

# Layout seen by the repository's scripts, which look for their siblings next to the repository:
#   /nsmbw/repo          the repository (bind mount)
#   /nsmbw/game          -> work/game: unpacked main.dol and RELs (unpack_game.py, prelink_rels.py)
#   /nsmbw/game-newer    -> work/game-newer: the same for Newer (newer_prelink.py)
#   /nsmbw/work          volume per checkout: game/, the Switch build tree, HOME (NuGet cache)
#   /nsmbw/switch-deps   volume shared by checkouts: Dawn and libuam (build-switch-deps.sh)
# The mount points are world-writable so that a new volume can be used by any user ID.
RUN mkdir -p /nsmbw/work /nsmbw/switch-deps \
    && chmod 1777 /nsmbw/work /nsmbw/switch-deps \
    && ln -s work/game /nsmbw/game \
    && ln -s work/game-newer /nsmbw/game-newer
# The container runs as the caller's user ID, which has no passwd entry; .NET's named mutexes (NuGet restore)
# fail without one, so build-in-container.sh adds it.
RUN chmod 666 /etc/passwd
ENV HOME=/nsmbw/work/home

WORKDIR /nsmbw/repo
