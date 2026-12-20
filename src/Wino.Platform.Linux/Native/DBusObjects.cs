using System.Runtime.InteropServices;

namespace Wino.Platform.Linux.Native;

/// <summary>One exported D-Bus interface. Both members run on the main context of the thread that registered it.</summary>
internal interface IDBusObject
{
    /// <summary>The reply tuple, or null for a method without a result. An exception becomes a D-Bus error.</summary>
    GLib.Variant? Call(string method, GLib.Variant parameters);

    GLib.Variant? Get(string property);
}

/// <summary>An exported interface without properties whose methods answer later, for work that must not hold the main loop.</summary>
internal interface IDBusDeferredObject
{
    /// <summary>Runs on the main context. Every call must end in one <see cref="DBusReply"/> answer; an exception becomes a D-Bus error.</summary>
    void Call(string method, GLib.Variant parameters, DBusReply reply);
}

/// <summary>The answer to one method call. It may be given from any thread; only the first answer is sent.</summary>
internal sealed class DBusReply
{
    private nint _invocation;

    internal DBusReply(nint invocation) => _invocation = invocation;

    public void Return(GLib.Variant? value)
    {
        if (Interlocked.Exchange(ref _invocation, 0) is var invocation and not 0) DBusObjects.Return(invocation, value);
    }

    public void Fail(string message)
    {
        if (Interlocked.Exchange(ref _invocation, 0) is var invocation and not 0) DBusObjects.Fail(invocation, message);
    }
}

/// <summary>
/// D-Bus objects exported through <c>g_dbus_connection_register_object</c> with function pointers, for the same reason as
/// <see cref="DBusSignals"/>: native code must not keep a managed delegate. The interface descriptions are parsed once
/// and kept for the life of the process.
/// </summary>
internal static unsafe partial class DBusObjects
{
    private const string Gio = "libgio-2.0.so.0";
    private const string GLibLibrary = "libglib-2.0.so.0";

    private static readonly Dictionary<string, nint> Interfaces = [];
    private static nint _table;

    public static uint Register(Gio.DBusConnection connection, string objectPath, string interfaceName, string introspectionXml, IDBusObject target)
        => RegisterTarget(connection, objectPath, interfaceName, introspectionXml, target);

    public static uint Register(Gio.DBusConnection connection, string objectPath, string interfaceName, string introspectionXml, IDBusDeferredObject target)
        => RegisterTarget(connection, objectPath, interfaceName, introspectionXml, target);

    private static uint RegisterTarget(Gio.DBusConnection connection, string objectPath, string interfaceName, string introspectionXml, object target)
    {
        if (!Interfaces.TryGetValue(interfaceName, out var description))
        {
            var node = g_dbus_node_info_new_for_xml(introspectionXml, out var parseError);
            if (node == 0) throw new InvalidOperationException(TakeMessage(parseError));
            description = g_dbus_node_info_lookup_interface(node, interfaceName);
            if (description == 0) throw new InvalidOperationException($"The description has no interface {interfaceName}.");
            Interfaces[interfaceName] = description;
        }
        if (_table == 0)
        {
            // GDBusInterfaceVTable: method_call, get_property, set_property and eight reserved pointers.
            var table = (nint*)NativeMemory.AllocZeroed(11, (nuint)sizeof(nint));
            table[0] = (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, nint, void>)&OnMethodCall;
            table[1] = (nint)(delegate* unmanaged<nint, nint, nint, nint, nint, nint, nint, nint>)&OnGetProperty;
            _table = (nint)table;
        }
        var handle = GCHandle.Alloc(target);
        var registration = g_dbus_connection_register_object(connection.Handle.DangerousGetHandle(), objectPath, description, _table,
            GCHandle.ToIntPtr(handle), &OnFree, out var error);
        if (registration != 0) return registration;
        handle.Free();
        throw new InvalidOperationException(TakeMessage(error));
    }

    public static void Unregister(Gio.DBusConnection connection, uint registration)
    {
        if (registration != 0) g_dbus_connection_unregister_object(connection.Handle.DangerousGetHandle(), registration);
    }

    [UnmanagedCallersOnly]
    private static void OnMethodCall(nint connection, nint sender, nint objectPath, nint interfaceName, nint methodName, nint parameters, nint invocation,
        nint userData)
    {
        DBusReply? deferred = null;
        try
        {
            var method = Marshal.PtrToStringUTF8(methodName) ?? string.Empty;
            var arguments = new GLib.Variant(new GLib.Internal.VariantUnownedHandle(parameters).OwnedCopy());
            switch (GCHandle.FromIntPtr(userData).Target)
            {
                case IDBusDeferredObject later:
                    deferred = new DBusReply(invocation);
                    later.Call(method, arguments, deferred);
                    break;
                case IDBusObject target:
                    Return(invocation, target.Call(method, arguments));
                    break;
                default:
                    throw new InvalidOperationException("The object is gone.");
            }
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "A D-Bus method call failed.");
            if (deferred is not null) deferred.Fail(exception.Message);
            else Fail(invocation, exception.Message);
        }
    }

    // Both take the invocation, which GDBus hands over with the call, and may run on any thread.
    internal static void Return(nint invocation, GLib.Variant? reply)
    {
        g_dbus_method_invocation_return_value(invocation, reply is null ? 0 : reply.Handle.DangerousGetHandle());
        GC.KeepAlive(reply);
    }

    internal static void Fail(nint invocation, string message)
        => g_dbus_method_invocation_return_dbus_error(invocation, "org.freedesktop.DBus.Error.Failed", message);

    // The result is transfer full, and the managed variant keeps its own reference.
    [UnmanagedCallersOnly]
    private static nint OnGetProperty(nint connection, nint sender, nint objectPath, nint interfaceName, nint propertyName, nint error, nint userData)
    {
        var name = Marshal.PtrToStringUTF8(propertyName) ?? string.Empty;
        try
        {
            if (GCHandle.FromIntPtr(userData).Target is IDBusObject target && target.Get(name) is { } value)
            {
                var result = g_variant_ref(value.Handle.DangerousGetHandle());
                GC.KeepAlive(value);
                return result;
            }
        }
        catch (Exception exception)
        {
            Serilog.Log.Warning(exception, "The D-Bus property {Property} could not be read.", name);
        }
        if (error != 0) g_set_error_literal(error, g_dbus_error_quark(), 0, $"The property {name} is not available.");
        return 0;
    }

    [UnmanagedCallersOnly]
    private static void OnFree(nint userData) => GCHandle.FromIntPtr(userData).Free();

    // GError: a quark, a code, then the message.
    private static string TakeMessage(nint error)
    {
        if (error == 0) return "Unknown D-Bus error.";
        var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? "Unknown D-Bus error.";
        g_error_free(error);
        return message;
    }

    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint g_dbus_node_info_new_for_xml(string xml, out nint error);

    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint g_dbus_node_info_lookup_interface(nint node, string name);

    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)]
    private static partial uint g_dbus_connection_register_object(nint connection, string objectPath, nint interfaceInfo, nint table, nint userData,
        delegate* unmanaged<nint, void> userDataFreeFunc, out nint error);

    [LibraryImport(Gio)]
    private static partial int g_dbus_connection_unregister_object(nint connection, uint registration);

    [LibraryImport(Gio)]
    private static partial void g_dbus_method_invocation_return_value(nint invocation, nint parameters);

    [LibraryImport(Gio, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void g_dbus_method_invocation_return_dbus_error(nint invocation, string errorName, string errorMessage);

    [LibraryImport(Gio)]
    private static partial uint g_dbus_error_quark();

    [LibraryImport(GLibLibrary)]
    private static partial nint g_variant_ref(nint value);

    [LibraryImport(GLibLibrary, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void g_set_error_literal(nint error, uint domain, int code, string message);

    [LibraryImport(GLibLibrary)]
    private static partial void g_error_free(nint error);
}
