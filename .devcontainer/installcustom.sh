#!/bin/sh
sudo apt update
sudo apt install -y telnet curl

# .NET 11 SDK pochodzi z obrazu bazowego (mcr.microsoft.com/devcontainers/dotnet:3-11.0).

# Install Node.js 26 LTS and npm (as specified in AGENTS.md)
curl -fsSL https://deb.nodesource.com/setup_26.x | sudo -E bash -
sudo apt-get install -y nodejs

# Verify versions
echo "Installed versions:"
echo ".NET version: $(dotnet --version)"
echo "Node.js version: $(node --version)"
echo "npm version: $(npm --version)"

# Install Playwright browsers for E2E testing
echo "Installing Playwright browsers..."
# Extract Playwright version from the test project file
PLAYWRIGHT_VERSION=$(grep 'Microsoft\.Playwright.*Version=' /Huherko.FakeSmtp.Tests/Huherko.FakeSmtp.Tests.csproj | head -1 | sed 's/.*Version="\([^"]*\)".*/\1/')
if [ -z "$PLAYWRIGHT_VERSION" ]; then
    echo "Warning: Could not detect Playwright version, falling back to latest"
    PLAYWRIGHT_VERSION="latest"
fi
echo "Detected Playwright version: $PLAYWRIGHT_VERSION"
npx --yes playwright@$PLAYWRIGHT_VERSION install chromium
npx --yes playwright@$PLAYWRIGHT_VERSION install-deps chromium