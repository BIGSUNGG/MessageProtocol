@echo off
rem Regenerates Test\MessageProtocol.Tests\Contracts\message-catalog.json (ADR-0010).
rem Review the diff before committing: it is the contract-change evidence.
setlocal
pushd "%~dp0.."
set "fixture=Test\MessageProtocol.Tests\bin\Release\net8.0\MessageProtocol.Tests.dll"
dotnet build "Test\MessageProtocol.Tests\MessageProtocol.Tests.csproj" -c Release --nologo -v quiet
if errorlevel 1 goto done
dotnet run --project "Test\MessageProtocol.ContractSnapshot\MessageProtocol.ContractSnapshot.csproj" -c Release --no-build -- --assembly "%fixture%" %*
:done
set "exitCode=%ERRORLEVEL%"
popd
exit /b %exitCode%
