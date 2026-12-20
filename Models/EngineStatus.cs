using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace NeVZapret.Models;

public enum EngineState { NotFound, Ready, Running, Error }

public sealed record EngineDetection(
    string? ExecutablePath,
    string? BundleDirectory,
    bool HasCygwinDll,
    bool HasWinDivertDll,
    bool HasWinDivertDriver,
    string Message);
