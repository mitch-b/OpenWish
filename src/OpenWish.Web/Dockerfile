FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra AS base
WORKDIR /app

ENV \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    LC_ALL=en_US.UTF-8 \
    LANG=en_US.UTF-8

EXPOSE 8080 8443

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0-resolute AS build

ARG TARGETPLATFORM
ARG TARGETARCH
ARG BUILD_CONFIGURATION=Release
ARG BUILD_VERSION=UNKNOWN
ARG GIT_SHA=UNKNOWN

WORKDIR /src

# Copy solution and project files first
COPY ["*.props", "./"]
COPY ["nuget.config", "./"]
COPY ["OpenWish.Web/OpenWish.Web.csproj", "OpenWish.Web/"]
COPY ["OpenWish.Web.Client/OpenWish.Web.Client.csproj", "OpenWish.Web.Client/"]
COPY ["OpenWish.ServiceDefaults/OpenWish.ServiceDefaults.csproj", "OpenWish.ServiceDefaults/"]
COPY ["OpenWish.Shared/OpenWish.Shared.csproj", "OpenWish.Shared/"]
COPY ["OpenWish.Application/OpenWish.Application.csproj", "OpenWish.Application/"]
COPY ["OpenWish.Data/OpenWish.Data.csproj", "OpenWish.Data/"]
RUN dotnet restore "OpenWish.Web/OpenWish.Web.csproj"

# Copy the rest of the code and publish
COPY . .
RUN dotnet publish "OpenWish.Web/OpenWish.Web.csproj" \
    -c $BUILD_CONFIGURATION \
    -o /app/publish \
    /p:UseAppHost=false \
    --arch $TARGETARCH
    # --self-contained false

RUN mkdir -m 700 /key-ring

FROM base AS final
WORKDIR /app
COPY --from=build --chown=$APP_UID:$APP_UID /key-ring /key-ring
COPY --from=build /app/publish .

# Set environment variable and start the app
ARG BUILD_VERSION
ARG GIT_SHA
ENV APP_VERSION=${BUILD_VERSION}.${GIT_SHA}

VOLUME ["/certs"]

ENTRYPOINT ["dotnet", "OpenWish.Web.dll"]
