FROM mcr.microsoft.com/dotnet/sdk:11.0-resolute

ENV DEBIAN_FRONTEND=noninteractive
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1
ENV DOTNET_NOLOGO=1
ENV PATH=/root/.dotnet/tools:$PATH

# Base utilities. `valgrind` is toolchain, not a convenience: bench/run_callgrind.sh
# shells out to `valgrind --tool=callgrind` for the instruction counts (Ir/op) —
# the one benchmark number that is independent of the host machine — and the
# script refuses to start without it.
RUN apt-get update && apt-get install -y --no-install-recommends \
    ca-certificates \
    curl \
    ripgrep \
    fd-find \
    jq \
    shellcheck \
    shfmt \
    xxd \
    gnupg \
    git \
    valgrind \
    && rm -rf /var/lib/apt/lists/*

# .NET 8 runtime alongside the image's .NET 10 SDK. The library and test project
# multi-target net8.0;net10.0, and the SDK alone cannot *run* the net8.0 test
# host — without this, `dotnet test` aborts on the net8.0 leg.
RUN curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh \
    && chmod +x /tmp/dotnet-install.sh \
    && /tmp/dotnet-install.sh --runtime dotnet --channel 8.0 --install-dir /usr/share/dotnet \
    && rm /tmp/dotnet-install.sh

# Global dotnet tools — best-practice C# toolchain
#   dotnet-format / csharpier        : formatting
#   dotnet-outdated-tool             : dependency update checks
#   docfx                            : API documentation site (docs/docfx.json)
#   dotnet-reportgenerator-globaltool: HTML coverage report (coverage.sh)
RUN dotnet tool install -g dotnet-format \
    && dotnet tool install -g dotnet-outdated-tool \
    && dotnet tool install -g csharpier \
    && dotnet tool install -g docfx \
    && dotnet tool install -g dotnet-reportgenerator-globaltool

# Node.js (LTS) for Claude Code
RUN curl -fsSL https://deb.nodesource.com/setup_lts.x | bash - \
    && apt-get install -y --no-install-recommends nodejs \
    && rm -rf /var/lib/apt/lists/*

# Claude Code
RUN npm install -g @anthropic-ai/claude-code

# GitHub CLI (gh) — installed from GitHub's official apt repository
RUN mkdir -p -m 755 /etc/apt/keyrings \
    && curl -fsSL https://cli.github.com/packages/githubcli-archive-keyring.gpg \
       -o /etc/apt/keyrings/githubcli-archive-keyring.gpg \
    && chmod go+r /etc/apt/keyrings/githubcli-archive-keyring.gpg \
    && echo "deb [arch=$(dpkg --print-architecture) signed-by=/etc/apt/keyrings/githubcli-archive-keyring.gpg] https://cli.github.com/packages stable main" \
       > /etc/apt/sources.list.d/github-cli.list \
    && apt-get update \
    && apt-get install -y --no-install-recommends gh \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /workspace

CMD ["/bin/bash"]
