using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace HappKillSwitch;

/// <summary>A filter as WFP reports it.</summary>
public sealed record InstalledFilter(
    int Index,
    string Name,
    IpVersion Version,
    FilterLifetime? Lifetime,
    byte Weight,
    FilterAction? Action,
    int ConditionCount,
    bool Disabled);

/// <summary>
/// Windows Filtering Platform calls. Ported from an earlier PowerShell version of this kill switch,
/// in use since 24.11.2026; the struct layouts are the same.
/// </summary>
public static class Wfp
{
    private static readonly Guid LayerConnectV4 = new("c38d57d1-05a7-4c33-904f-7fbceee60e82");
    private static readonly Guid LayerConnectV6 = new("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
    private static readonly Guid CondAppId = new("d78e1e87-8644-4ea5-9437-d809ecefc971");
    private static readonly Guid CondRemoteAddr = new("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
    private static readonly Guid CondIfType = new("daf8cd14-e09e-4c93-a5ae-c5c13b73ffca");
    private static readonly Guid CondRemotePort = new("c35a604d-d22b-4e1a-91b4-68f674ee674b");

    private const uint FWP_UINT8 = 1, FWP_UINT16 = 2, FWP_UINT32 = 3, FWP_BYTE_BLOB_TYPE = 12;
    private const uint FWP_V4_ADDR_MASK = 0x100, FWP_V6_ADDR_MASK = 0x101;
    private const uint MATCH_EQUAL = 0, MATCH_NOT_EQUAL = 10;
    private const uint ACTION_BLOCK = 0x1001, ACTION_PERMIT = 0x1002;
    private const uint FILTER_FLAG_PERSISTENT = 0x1, FILTER_FLAG_BOOTTIME = 0x2, FILTER_FLAG_DISABLED = 0x20;
    private const uint PROVIDER_FLAG_PERSISTENT = 0x1, SUBLAYER_FLAG_PERSISTENT = 0x1;
    private const uint SESSION_FLAG_DYNAMIC = 0x1;
    private const uint RPC_C_AUTHN_WINNT = 10;
    private const uint ERROR_ACCESS_DENIED = 5;
    private const uint E_FILTER_NOT_FOUND = 0x80320003, E_PROVIDER_NOT_FOUND = 0x80320005, E_SUBLAYER_NOT_FOUND = 0x80320007;

    /// <summary>Highest sublayer weight: our block is evaluated next to every other sublayer.</summary>
    public const ushort SubLayerWeight = 0xFFFF;

    /// <summary>
    /// Replaces the filters of <paramref name="keys"/> with <paramref name="plan"/> in one transaction:
    /// there is no moment without filters, and on any error nothing changes.
    /// </summary>
    public static void Install(WfpKeys keys, IReadOnlyList<FilterSpec> plan)
    {
        using var engine = Engine.Open(dynamicSession: false);
        engine.Install(keys, plan);
    }

    /// <summary>
    /// Adds filters next to the installed ones, in one transaction. The sublayer must exist.
    /// </summary>
    public static void AddFilters(WfpKeys keys, IReadOnlyList<FilterSpec> filters)
    {
        using var engine = Engine.Open(dynamicSession: false);
        engine.AddFilters(keys, filters);
    }

    /// <summary>Removes every object of <paramref name="keys"/> in one transaction.</summary>
    public static void Remove(WfpKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        using var engine = Engine.Open(dynamicSession: false);
        engine.InTransaction(e => RemoveIn(e, keys));
    }

    /// <summary>Filters present now, or null when the sublayer does not exist. Needs Administrator.</summary>
    /// <exception cref="UnauthorizedAccessException">Not running as Administrator.</exception>
    public static IReadOnlyList<InstalledFilter>? Read(WfpKeys keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        using var engine = Engine.Open(dynamicSession: false);
        var sl = keys.SubLayerKey;
        uint rc = Native.FwpmSubLayerGetByKey0(engine.Handle, ref sl, out var sp);
        if (rc == E_SUBLAYER_NOT_FOUND)
        {
            return null;
        }

        if (rc == ERROR_ACCESS_DENIED)
        {
            throw new UnauthorizedAccessException("Reading WFP filters needs Administrator.");
        }

        Check(rc, "read sublayer");
        Native.FwpmFreeMemory0(ref sp);

        var list = new List<InstalledFilter>();
        for (int i = 0; i < WfpKeys.FilterSlots; i++)
        {
            var k = keys.FilterKey(i);
            if (Native.FwpmFilterGetByKey0(engine.Handle, ref k, out var fp) != 0)
            {
                continue;
            }

            try
            {
                var f = Marshal.PtrToStructure<Filter>(fp);
                FilterLifetime? life = (f.flags & FILTER_FLAG_BOOTTIME) != 0 ? FilterLifetime.BootTime
                    : (f.flags & FILTER_FLAG_PERSISTENT) != 0 ? FilterLifetime.Persistent : FilterLifetime.UntilReboot;
                FilterAction? action = f.action.type switch
                {
                    ACTION_PERMIT => FilterAction.Permit,
                    ACTION_BLOCK => FilterAction.Block,
                    _ => null,
                };
                string name = f.displayData.name ?? string.Empty;
                const string prefix = "Happ kill switch: ";
                list.Add(new InstalledFilter(
                    i,
                    name.StartsWith(prefix, StringComparison.Ordinal) ? name[prefix.Length..] : name,
                    f.layerKey == LayerConnectV6 ? IpVersion.V6 : IpVersion.V4,
                    life,
                    f.weight.type == FWP_UINT8 ? (byte)f.weight.value : (byte)0,
                    action,
                    (int)f.numFilterConditions,
                    (f.flags & FILTER_FLAG_DISABLED) != 0));
            }
            finally
            {
                Native.FwpmFreeMemory0(ref fp);
            }
        }

        return list;
    }

    private static void RemoveIn(IntPtr e, WfpKeys keys)
    {
        for (int i = 0; i < WfpKeys.FilterSlots; i++)
        {
            var k = keys.FilterKey(i);
            uint rc = Native.FwpmFilterDeleteByKey0(e, ref k);
            if (rc != 0 && rc != E_FILTER_NOT_FOUND)
            {
                Check(rc, "delete filter");
            }
        }

        var sl = keys.SubLayerKey;
        uint r1 = Native.FwpmSubLayerDeleteByKey0(e, ref sl);
        if (r1 != 0 && r1 != E_SUBLAYER_NOT_FOUND)
        {
            Check(r1, "delete sublayer");
        }

        var pk = keys.ProviderKey;
        uint r2 = Native.FwpmProviderDeleteByKey0(e, ref pk);
        if (r2 != 0 && r2 != E_PROVIDER_NOT_FOUND)
        {
            Check(r2, "delete provider");
        }
    }

    private static void AddFilter(IntPtr e, Mem mem, WfpKeys keys, FilterSpec spec, bool dynamicSession)
    {
        var conds = spec.Conditions.Select(c => ToNative(mem, c, spec.Version)).ToArray();
        var f = new Filter
        {
            filterKey = keys.FilterKey(spec.Index),
            flags = dynamicSession ? 0 : spec.Lifetime switch
            {
                FilterLifetime.BootTime => FILTER_FLAG_BOOTTIME,
                FilterLifetime.UntilReboot => 0,
                _ => FILTER_FLAG_PERSISTENT,
            },
            providerKey = mem.Put(keys.ProviderKey),
            layerKey = spec.Version == IpVersion.V6 ? LayerConnectV6 : LayerConnectV4,
            subLayerKey = keys.SubLayerKey,
            numFilterConditions = (uint)conds.Length,
            filterCondition = conds.Length == 0 ? IntPtr.Zero : mem.PutArray(conds),
        };
        f.displayData.name = "Happ kill switch: " + spec.Name;
        f.weight.type = FWP_UINT8;
        f.weight.value = spec.Weight;
        f.action.type = spec.Action == FilterAction.Permit ? ACTION_PERMIT : ACTION_BLOCK;
        Check(Native.FwpmFilterAdd0(e, ref f, IntPtr.Zero, out _), $"add filter '{spec.Name}'");
    }

    private static Condition ToNative(Mem mem, FilterCondition c, IpVersion version) => c switch
    {
        AppCondition a => Cond(CondAppId, MATCH_EQUAL, FWP_BYTE_BLOB_TYPE, mem.AppId(a.Path)),
        RemotePortCondition p => Cond(CondRemotePort, MATCH_EQUAL, FWP_UINT16, p.Port),
        NotInterfaceTypeCondition t => Cond(CondIfType, MATCH_NOT_EQUAL, FWP_UINT32, t.InterfaceType),
        RemoteSubnetCondition s => Subnet(mem, s.Network, version),
        _ => throw new NotSupportedException(c.GetType().Name),
    };

    private static Condition Subnet(Mem mem, IPNetwork net, IpVersion version)
    {
        byte[] b = net.BaseAddress.GetAddressBytes();
        bool v6 = net.BaseAddress.AddressFamily == AddressFamily.InterNetworkV6;
        if (v6 != (version == IpVersion.V6))
        {
            throw new ArgumentException($"Subnet {net} does not match a {version} layer.", nameof(net));
        }

        if (v6)
        {
            var a = new V6Mask { addr = b, prefixLength = (byte)net.PrefixLength };
            return Cond(CondRemoteAddr, MATCH_EQUAL, FWP_V6_ADDR_MASK, mem.Put(a));
        }

        var m = new V4Mask
        {
            addr = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3],
            mask = net.PrefixLength == 0 ? 0u : uint.MaxValue << (32 - net.PrefixLength),
        };
        return Cond(CondRemoteAddr, MATCH_EQUAL, FWP_V4_ADDR_MASK, mem.Put(m));
    }

    private static Condition Cond(Guid field, uint match, uint type, IntPtr value)
    {
        var c = new Condition { fieldKey = field, matchType = match };
        c.value.type = type;
        c.value.value = value;
        return c;
    }

    private static Condition Cond(Guid field, uint match, uint type, uint scalar) => Cond(field, match, type, (nint)scalar);

    private static void Check(uint rc, string what)
    {
        if (rc != 0)
        {
            throw new WfpException(rc, $"{what}: WFP error 0x{rc:X8} ({new Win32Exception(unchecked((int)rc)).Message})");
        }
    }

    /// <summary>
    /// A dynamic WFP session: everything installed through it vanishes when it is disposed or the
    /// process dies, so a crashed self-test cannot leave filters behind.
    /// </summary>
    public static IWfpSession OpenDynamicSession() => Engine.Open(dynamicSession: true);

    public interface IWfpSession : IDisposable
    {
        /// <summary>Same as <see cref="Wfp.Install"/>, inside this session.</summary>
        void Install(WfpKeys keys, IReadOnlyList<FilterSpec> plan);

        /// <summary>Same as <see cref="Wfp.AddFilters"/>, inside this session.</summary>
        void AddFilters(WfpKeys keys, IReadOnlyList<FilterSpec> filters);
    }

    /// <summary>WFP engine handle; a dynamic session drops its objects when the handle closes.</summary>
    private sealed class Engine : IWfpSession
    {
        private readonly bool dynamicSession;

        public IntPtr Handle { get; }

        private Engine(IntPtr handle, bool dynamicSession)
        {
            Handle = handle;
            this.dynamicSession = dynamicSession;
        }

        public void Install(WfpKeys keys, IReadOnlyList<FilterSpec> plan)
        {
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(plan);
            InTransaction(e =>
            {
                RemoveIn(e, keys);
                using var mem = new Mem();

                var provider = new Provider { providerKey = keys.ProviderKey, flags = dynamicSession ? 0 : PROVIDER_FLAG_PERSISTENT };
                provider.displayData.name = keys.DisplayName;
                Check(Native.FwpmProviderAdd0(e, ref provider, IntPtr.Zero), "add provider");

                var subLayer = new SubLayer
                {
                    subLayerKey = keys.SubLayerKey,
                    flags = dynamicSession ? 0 : SUBLAYER_FLAG_PERSISTENT,
                    providerKey = mem.Put(keys.ProviderKey),
                    weight = SubLayerWeight,
                };
                subLayer.displayData.name = keys.DisplayName;
                Check(Native.FwpmSubLayerAdd0(e, ref subLayer, IntPtr.Zero), "add sublayer");

                foreach (var spec in plan)
                {
                    AddFilter(e, mem, keys, spec, dynamicSession);
                }
            });
        }

        public void AddFilters(WfpKeys keys, IReadOnlyList<FilterSpec> filters)
        {
            ArgumentNullException.ThrowIfNull(keys);
            ArgumentNullException.ThrowIfNull(filters);
            InTransaction(e =>
            {
                using var mem = new Mem();
                foreach (var spec in filters)
                {
                    AddFilter(e, mem, keys, spec, dynamicSession);
                }
            });
        }

        public static Engine Open(bool dynamicSession)
        {
            uint rc;
            IntPtr e;
            if (dynamicSession)
            {
                var s = new Session { flags = SESSION_FLAG_DYNAMIC };
                s.displayData.name = "Kill Switch for Happ self-test";
                rc = Native.FwpmEngineOpen0Session(null, RPC_C_AUTHN_WINNT, IntPtr.Zero, ref s, out e);
            }
            else
            {
                rc = Native.FwpmEngineOpen0(null, RPC_C_AUTHN_WINNT, IntPtr.Zero, IntPtr.Zero, out e);
            }

            Check(rc, "open WFP engine");
            return new Engine(e, dynamicSession);
        }

        public void InTransaction(Action<IntPtr> body)
        {
            Check(Native.FwpmTransactionBegin0(Handle, 0), "begin transaction");
            try
            {
                body(Handle);
                Check(Native.FwpmTransactionCommit0(Handle), "commit");
            }
            catch
            {
                _ = Native.FwpmTransactionAbort0(Handle);
                throw;
            }
        }

        public void Dispose() => _ = Native.FwpmEngineClose0(Handle);
    }

    /// <summary>Unmanaged memory for condition values; lives until the transaction is committed.</summary>
    private sealed class Mem : IDisposable
    {
        private readonly List<IntPtr> hglobal = [];
        private readonly List<IntPtr> appIds = [];

        public IntPtr Put<T>(T s)
            where T : struct
        {
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf<T>());
            hglobal.Add(p);
            Marshal.StructureToPtr(s, p, false);
            return p;
        }

        public IntPtr PutArray(Condition[] c)
        {
            int sz = Marshal.SizeOf<Condition>();
            IntPtr p = Marshal.AllocHGlobal(sz * c.Length);
            hglobal.Add(p);
            for (int i = 0; i < c.Length; i++)
            {
                Marshal.StructureToPtr(c[i], p + (i * sz), false);
            }

            return p;
        }

        public IntPtr AppId(string path)
        {
            Check(Native.FwpmGetAppIdFromFileName0(path, out var id), "app id for " + path);
            appIds.Add(id);
            return id;
        }

        public void Dispose()
        {
            foreach (var p in hglobal)
            {
                Marshal.FreeHGlobal(p);
            }

            for (int i = 0; i < appIds.Count; i++)
            {
                var a = appIds[i];
                Native.FwpmFreeMemory0(ref a);
            }
        }
    }

#pragma warning disable IDE1006, SA1307, CA1823 // native field names as in fwpmtypes.h
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public uint size; public IntPtr data; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Display { public string? name; public string? description; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Value { public uint type; public IntPtr value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Condition { public Guid fieldKey; public uint matchType; public Value value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmAction { public uint type; public Guid filterType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct V4Mask { public uint addr; public uint mask; }

    [StructLayout(LayoutKind.Sequential)]
    private struct V6Mask
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] addr;
        public byte prefixLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Provider
    {
        public Guid providerKey; public Display displayData; public uint flags; public Blob providerData; public IntPtr serviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SubLayer
    {
        public Guid subLayerKey; public Display displayData; public uint flags; public IntPtr providerKey;
        public Blob providerData; public ushort weight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Filter
    {
        public Guid filterKey; public Display displayData; public uint flags; public IntPtr providerKey;
        public Blob providerData; public Guid layerKey; public Guid subLayerKey; public Value weight;
        public uint numFilterConditions; public IntPtr filterCondition; public FwpmAction action;
        public ulong context0; public ulong context1;   // union { UINT64 rawContext; GUID providerContextKey; }
        public IntPtr reserved; public ulong filterId; public Value effectiveWeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Session
    {
        public Guid sessionKey; public Display displayData; public uint flags; public uint txnWaitTimeoutInMSec;
        public uint processId; public IntPtr sid; public IntPtr username; public int kernelMode;
    }
#pragma warning restore IDE1006, SA1307, CA1823

    // Struct arguments carry strings, so runtime marshalling (DllImport) is used.
#pragma warning disable SYSLIB1054
    private static class Native
    {
        private const string Dll = "fwpuclnt.dll";

        [DllImport(Dll)] public static extern uint FwpmEngineOpen0(string? server, uint authn, IntPtr identity, IntPtr session, out IntPtr engine);

        [DllImport(Dll, EntryPoint = "FwpmEngineOpen0")]
        public static extern uint FwpmEngineOpen0Session(string? server, uint authn, IntPtr identity, ref Session session, out IntPtr engine);

        [DllImport(Dll)] public static extern uint FwpmEngineClose0(IntPtr engine);

        [DllImport(Dll)] public static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);

        [DllImport(Dll)] public static extern uint FwpmTransactionCommit0(IntPtr engine);

        [DllImport(Dll)] public static extern uint FwpmTransactionAbort0(IntPtr engine);

        [DllImport(Dll)] public static extern uint FwpmProviderAdd0(IntPtr engine, ref Provider p, IntPtr sd);

        [DllImport(Dll)] public static extern uint FwpmProviderDeleteByKey0(IntPtr engine, ref Guid key);

        [DllImport(Dll)] public static extern uint FwpmSubLayerAdd0(IntPtr engine, ref SubLayer s, IntPtr sd);

        [DllImport(Dll)] public static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid key);

        [DllImport(Dll)] public static extern uint FwpmSubLayerGetByKey0(IntPtr engine, ref Guid key, out IntPtr s);

        [DllImport(Dll)] public static extern uint FwpmFilterAdd0(IntPtr engine, ref Filter f, IntPtr sd, out ulong id);

        [DllImport(Dll)] public static extern uint FwpmFilterDeleteByKey0(IntPtr engine, ref Guid key);

        [DllImport(Dll)] public static extern uint FwpmFilterGetByKey0(IntPtr engine, ref Guid key, out IntPtr f);

        [DllImport(Dll, CharSet = CharSet.Unicode)] public static extern uint FwpmGetAppIdFromFileName0(string file, out IntPtr appId);

        [DllImport(Dll)] public static extern void FwpmFreeMemory0(ref IntPtr p);
    }
#pragma warning restore SYSLIB1054
}

public sealed class WfpException : Exception
{
    public WfpException()
    {
    }

    public WfpException(string message)
        : base(message)
    {
    }

    public WfpException(string message, Exception inner)
        : base(message, inner)
    {
    }

    public WfpException(uint code, string message)
        : base(message) => Code = code;

    public uint Code { get; }
}
