@echo off
rem MP-F04 — Unity 배포 산출물 정적 검증 (scripts/check-unity-linkxml 와 동일 절차).
setlocal
pushd "%~dp0.."

set "tool=Test\MessageProtocol.UnityLink\MessageProtocol.UnityLink.csproj"
set "fixtures=Test\MessageProtocol.NetStandardFixtures\bin\Release\netstandard2.1\MessageProtocol.NetStandardFixtures.dll"
set "consumer=Test\MessageProtocol.Tests\bin\Release\net8.0\MessageProtocol.Tests.dll"
set "manifest=artifacts\unity-link\Assets\MessageProtocol.Consumer\link.xml"
set "mutants=artifacts\unity-link\mutants"
set "packages=artifacts\packages-linkxml"

dotnet build Test\MessageProtocol.Tests\MessageProtocol.Tests.csproj -c Release --nologo -v quiet
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --validate Source\MessageProtocol\link.xml
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --assembly "%consumer%" --assembly "%fixtures%" --out "%manifest%"
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --assembly "%consumer%" --assembly "%fixtures%" --check "%manifest%"
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --assembly "%consumer%" --assembly "%fixtures%" --verify-mutations "%manifest%" --mutations-out "%mutants%"
if errorlevel 1 goto done

dotnet pack Source\MessageProtocol\MessageProtocol.csproj -c Release -o "%packages%" --nologo -v quiet
if errorlevel 1 goto done
dotnet pack Source\MessageProtocol.Core\MessageProtocol.Core.csproj -c Release -o "%packages%" --nologo -v quiet
if errorlevel 1 goto done

for %%f in ("%packages%\MessageProtocol.*.nupkg") do (
  dotnet run --project "%tool%" -c Release --no-build -- --package "%%~ff"
  if errorlevel 1 goto done
)

:done
set "code=%errorlevel%"
popd
exit /b %code%
