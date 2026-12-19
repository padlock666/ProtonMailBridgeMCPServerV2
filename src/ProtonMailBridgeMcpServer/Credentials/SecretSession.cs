using System.Runtime.InteropServices;

namespace ProtonMailBridgeMcpServer;

internal sealed partial class SecretSession : ISecretSession
{
    private const string Glib = "libglib-2.0.so.0";
    private const string Secret = "libsecret-1.so.0";
    private readonly List<nint> strings = [];
    private readonly nint glib;
    private readonly nint schema;
    private readonly nint attributes;
    private readonly nint cancellable;
    private readonly CancellationTokenRegistration cancellation;
    private bool disposed;

    public SecretSession(IReadOnlyDictionary<string, string> values, CancellationToken token)
    {
        try
        {
            glib = NativeLibrary.Load(Glib);
            nint hash = NativeLibrary.GetExport(glib, "g_str_hash");
            nint equal = NativeLibrary.GetExport(glib, "g_str_equal");
            attributes = g_hash_table_new(hash, equal);
            nint types = g_hash_table_new(hash, equal);
            try
            {
                // Both tables borrow UTF-8 data for this scope. SECRET_SCHEMA_ATTRIBUTE_STRING = 0.
                foreach (var (key, value) in values)
                {
                    nint name = Allocate(key);
                    g_hash_table_insert(types, name, 0);
                    g_hash_table_insert(attributes, name, Allocate(value));
                }
                schema = secret_schema_newv(Allocate("org.protonmail_mcp.Bridge"), 0, types);
                if (schema == 0)
                    throw new MailException("credential_unavailable");
            }
            finally
            {
                g_hash_table_unref(types);
            }
            cancellable = g_cancellable_new();
            cancellation = token.Register(() => g_cancellable_cancel(cancellable));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private nint Allocate(string value)
    {
        nint pointer = Marshal.StringToCoTaskMemUTF8(value);
        strings.Add(pointer);
        return pointer;
    }

    public nint Lookup(out nint error) =>
        secret_password_lookupv_sync(schema, attributes, cancellable, out error);

    public bool Store(string password, out nint error)
    {
        nint bytes = Marshal.StringToCoTaskMemUTF8(password);
        try
        {
            return secret_password_storev_sync(schema, attributes, Allocate("default"),
                Allocate("Proton Mail Bridge MCP"), bytes, cancellable, out error) != 0;
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUTF8(bytes);
        }
    }

    public bool Remove(out nint error) =>
        secret_password_clearv_sync(schema, attributes, cancellable, out error) != 0;

    public void FreePassword(nint password) => secret_password_free(password);
    public void FreeError(nint error) => g_error_free(error);

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        cancellation.Dispose();
        if (cancellable != 0) g_object_unref(cancellable);
        if (schema != 0) secret_schema_unref(schema);
        if (attributes != 0) g_hash_table_unref(attributes);
        foreach (nint pointer in strings) Marshal.FreeCoTaskMem(pointer);
        if (glib != 0) NativeLibrary.Free(glib);
    }

    [LibraryImport(Glib)] private static partial nint g_hash_table_new(nint hash, nint equal);
    [LibraryImport(Glib)] private static partial int g_hash_table_insert(nint table, nint key, nint value);
    [LibraryImport(Glib)] private static partial void g_hash_table_unref(nint table);
    [LibraryImport(Glib)] private static partial void g_error_free(nint error);
    [LibraryImport("libgio-2.0.so.0")] private static partial nint g_cancellable_new();
    [LibraryImport("libgio-2.0.so.0")] private static partial void g_cancellable_cancel(nint cancellable);
    [LibraryImport("libgobject-2.0.so.0")] private static partial void g_object_unref(nint instance);

    [LibraryImport(Secret)] private static partial nint secret_schema_newv(nint name, int flags, nint types);
    [LibraryImport(Secret)] private static partial void secret_schema_unref(nint schema);
    [LibraryImport(Secret)]
    private static partial nint secret_password_lookupv_sync(
        nint schema, nint attributes, nint cancellable, out nint error);
    [LibraryImport(Secret)]
    private static partial int secret_password_storev_sync(
        nint schema, nint attributes, nint collection, nint label, nint password,
        nint cancellable, out nint error);
    [LibraryImport(Secret)]
    private static partial int secret_password_clearv_sync(
        nint schema, nint attributes, nint cancellable, out nint error);
    [LibraryImport(Secret)] private static partial void secret_password_free(nint password);
}
