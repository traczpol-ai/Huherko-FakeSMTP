FROM mcr.microsoft.com/devcontainers/dotnet:2-11.0

COPY .devcontainer/installcustom.sh /
COPY Huherko.FakeSmtp.Tests/Huherko.FakeSmtp.Tests.csproj /Huherko.FakeSmtp.Tests/Huherko.FakeSmtp.Tests.csproj
RUN /bin/sh /installcustom.sh