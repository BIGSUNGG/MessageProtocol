@echo off
rem MP-F04 — Unity 배포 산출물 정적 검증 (scripts/check-unity-linkxml 와 동일 절차).
setlocal
pushd "%~dp0.."

set "tool=Test\MessageProtocol.UnityLink\MessageProtocol.UnityLink.csproj"
set "fixtures=Test\MessageProtocol.NetStandardFixtures\bin\Release\netstandard2.1\MessageProtocol.NetStandardFixtures.dll"
set "consumer=Test\MessageProtocol.Tests\bin\Release\net8.0\MessageProtocol.Tests.dll"
set "manifest=artifacts\unity-link\MessageProtocol.consumer.link.xml"

dotnet build Test\MessageProtocol.Tests\MessageProtocol.Tests.csproj -c Release --nologo -v quiet
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --validate Source\MessageProtocol\link.xml
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --assembly "%consumer%" --assembly "%fixtures%" --out "%manifest%"
if errorlevel 1 goto done

dotnet run --project "%tool%" -c Release --no-build -- --assembly "%consumer%" --assembly "%fixtures%" --check "%manifest%"
if errorlevel 1 goto done

:done
set "code=%errorlevel%"
popd
exit /b %code%
