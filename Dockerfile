FROM mcr.microsoft.com/dotnet/sdk:11.0.100 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Build.targets Directory.Packages.props global.json nuget.config ./
COPY build/MS.Microservice.StringSyntax.Analyzers/MS.Microservice.StringSyntax.Analyzers.csproj build/MS.Microservice.StringSyntax.Analyzers/
COPY build/MS.Microservice.ValueObjects.Generator/MS.Microservice.ValueObjects.Generator.csproj build/MS.Microservice.ValueObjects.Generator/
COPY MS.Microservice.Idempotency/src/MS.Microservice.Idempotency.EFCore/MS.Microservice.Idempotency.EFCore.csproj MS.Microservice.Idempotency/src/MS.Microservice.Idempotency.EFCore/
COPY MS.Microservice.Idempotency/src/MS.Microservice.Idempotency.Mvc/MS.Microservice.Idempotency.Mvc.csproj MS.Microservice.Idempotency/src/MS.Microservice.Idempotency.Mvc/
COPY MS.Microservice.Logging/src/MS.Microservice.Logging.AspNetCore/MS.Microservice.Logging.AspNetCore.csproj MS.Microservice.Logging/src/MS.Microservice.Logging.AspNetCore/
COPY MS.Microservice.Logging/src/MS.Microservice.Logging.Core/MS.Microservice.Logging.Core.csproj MS.Microservice.Logging/src/MS.Microservice.Logging.Core/
COPY samples/Reference/MS.Microservice.Reference.Application/MS.Microservice.Reference.Application.csproj samples/Reference/MS.Microservice.Reference.Application/
COPY samples/Reference/MS.Microservice.Reference.Domain/MS.Microservice.Reference.Domain.csproj samples/Reference/MS.Microservice.Reference.Domain/
COPY samples/Reference/MS.Microservice.Reference.Persistence/MS.Microservice.Reference.Persistence.csproj samples/Reference/MS.Microservice.Reference.Persistence/
COPY samples/Reference/MS.Microservice.Reference.Web/MS.Microservice.Reference.Web.csproj samples/Reference/MS.Microservice.Reference.Web/
COPY MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/MS.Microservice.AspNetCore.csproj MS.Microservice.AspNetCore/src/MS.Microservice.AspNetCore/
COPY src/MS.Microservice.Core/MS.Microservice.Core.csproj src/MS.Microservice.Core/
COPY src/MS.Microservice.Domain.Primitives/MS.Microservice.Domain.Primitives.csproj src/MS.Microservice.Domain.Primitives/
COPY src/MS.Microservice.Threading/MS.Microservice.Threading.csproj src/MS.Microservice.Threading/
COPY MS.Microservice.Messaging/src/MS.Microservice.Messaging.Abstractions/MS.Microservice.Messaging.Abstractions.csproj MS.Microservice.Messaging/src/MS.Microservice.Messaging.Abstractions/
COPY MS.Microservice.Messaging/src/MS.Microservice.Messaging.RabbitMQ/MS.Microservice.Messaging.RabbitMQ.csproj MS.Microservice.Messaging/src/MS.Microservice.Messaging.RabbitMQ/
COPY MS.Microservice.Messaging/src/MS.Microservice.Messaging.SelfManaged.EFCore/MS.Microservice.Messaging.SelfManaged.EFCore.csproj MS.Microservice.Messaging/src/MS.Microservice.Messaging.SelfManaged.EFCore/
COPY MS.Microservice.Messaging/src/MS.Microservice.Messaging.Wolverine/MS.Microservice.Messaging.Wolverine.csproj MS.Microservice.Messaging/src/MS.Microservice.Messaging.Wolverine/
COPY src/MS.Microservice.Observability/MS.Microservice.Observability.csproj src/MS.Microservice.Observability/
COPY MS.Microservice.Localization/src/MS.Microservice.Localization/MS.Microservice.Localization.csproj MS.Microservice.Localization/src/MS.Microservice.Localization/
COPY MS.Microservice.Localization/src/MS.Microservice.Localization.AspNetCore/MS.Microservice.Localization.AspNetCore.csproj MS.Microservice.Localization/src/MS.Microservice.Localization.AspNetCore/
RUN dotnet restore samples/Reference/MS.Microservice.Reference.Web/MS.Microservice.Reference.Web.csproj
COPY . .
RUN dotnet publish samples/Reference/MS.Microservice.Reference.Web/MS.Microservice.Reference.Web.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 8080
ENV ASPNETCORE_URLS=http://+:8080
USER $APP_UID
ENTRYPOINT ["dotnet", "MS.Microservice.Reference.Web.dll"]
