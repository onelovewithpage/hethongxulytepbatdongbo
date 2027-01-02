FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/FileProcessing.Shared/FileProcessing.Shared.csproj src/FileProcessing.Shared/
COPY src/FileProcessing.Worker/FileProcessing.Worker.csproj src/FileProcessing.Worker/
RUN dotnet restore src/FileProcessing.Worker/FileProcessing.Worker.csproj

COPY src/FileProcessing.Shared/ src/FileProcessing.Shared/
COPY src/FileProcessing.Worker/ src/FileProcessing.Worker/
RUN dotnet publish src/FileProcessing.Worker/FileProcessing.Worker.csproj -c Release -o /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 5001
ENTRYPOINT ["dotnet", "FileProcessing.Worker.dll"]
