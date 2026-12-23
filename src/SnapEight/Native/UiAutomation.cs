using System.Runtime.InteropServices;

namespace SnapEight.Native;

/// <summary>Un oggetto COM libero da apartment: il riferimento si rilascia da solo, anche se nessuno lo chiude.</summary>
internal sealed unsafe class ComHandle : SafeHandle
{
    public ComHandle(IntPtr unknown) : base(IntPtr.Zero, ownsHandle: true) => SetHandle(unknown);

    public override bool IsInvalid => handle == IntPtr.Zero;

    protected override bool ReleaseHandle()
    {
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(void***)handle)[2])(handle);
        return true;
    }
}

/// <summary>Un elemento che scorre in verticale, come lo dichiara il programma: rettangolo in pixel dello schermo, percentuali 0–100.</summary>
internal sealed record UiScrollable(ComHandle Element, Rectangle Bounds, double Percent, double ViewSize);

/// <summary>
/// UI Automation di Windows, chiamata dalla vtable come <see cref="Direct2D"/>: trova gli elementi che scorrono e li fa scorrere.
/// Le chiamate aspettano l'altro programma (al massimo <see cref="TimeoutMs"/>): mai dal thread dell'interfaccia.
/// </summary>
internal static unsafe partial class UiAutomation
{
    private const uint TimeoutMs = 1500;

    [StructLayout(LayoutKind.Sequential)]
    private struct Variant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public long Value, Extra;
    }

    private const ushort VtDouble = 5, VtBool = 11;

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid clsid, IntPtr outer, uint context, in Guid iid, out IntPtr instance);

    [LibraryImport("oleaut32.dll")]
    private static partial int VariantClear(Variant* variant);

    private static readonly Guid ClsidCUIAutomation8 = new("e22ad333-b25f-460c-83d0-0581107395c9");
    private static readonly Guid IidIUIAutomation2 = new("34723aff-0c9d-49d0-9896-7ab52df8cd8a");
    private static readonly Guid IidScrollPattern = new("88f4d42a-e881-459d-a77c-73bbbb7e02dc");

    // Indici nella vtable (IUnknown occupa 0..2), da UIAutomationClient.h
    private const int AutomationElementFromHandle = 6, AutomationCreateCacheRequest = 20, AutomationCreatePropertyCondition = 23,
        AutomationVariantToRect = 45, AutomationPutConnectionTimeout = 61, AutomationPutTransactionTimeout = 63;
    private const int ElementFindAllBuildCache = 8, ElementGetCachedPropertyValue = 12, ElementGetCurrentPatternAs = 14;
    private const int ArrayGetLength = 3, ArrayGetElement = 4, CacheAddProperty = 3;
    private const int ScrollSetPercent = 4, ScrollGetVerticalPercent = 6, ScrollGetVerticalViewSize = 8;

    private const int BoundingRectangle = 30001, VerticalPercent = 30055, VerticalViewSize = 30056, VerticallyScrollable = 30058;
    private const int ScrollPatternId = 10004, TreeScopeDescendants = 4;
    private const double NoScroll = -1;

    private static readonly Lock Gate = new();
    private static IntPtr _automation, _condition, _cache;

    private static void** Vtable(IntPtr unknown) => *(void***)unknown;

    private static void Release(IntPtr unknown)
    {
        if (unknown != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Vtable(unknown)[2])(unknown);
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0) throw new COMException(what, hr);
    }

    private static void EnsureCreated()
    {
        lock (Gate)
        {
            if (_cache != IntPtr.Zero) return;
            if (_automation == IntPtr.Zero)
            {
                Check(CoCreateInstance(ClsidCUIAutomation8, IntPtr.Zero, 1 /* in-process */, IidIUIAutomation2, out _automation), "CUIAutomation8");
                var setTimeout = Vtable(_automation);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)setTimeout[AutomationPutConnectionTimeout])(_automation, TimeoutMs);
                ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)setTimeout[AutomationPutTransactionTimeout])(_automation, TimeoutMs);
            }
            if (_condition == IntPtr.Zero)
            {
                IntPtr condition;
                var yes = new Variant { Type = VtBool, Value = 0xFFFF };
                Check(((delegate* unmanaged[Stdcall]<IntPtr, int, Variant, IntPtr*, int>)Vtable(_automation)[AutomationCreatePropertyCondition])(
                    _automation, VerticallyScrollable, yes, &condition), "CreatePropertyCondition");
                _condition = condition;
            }
            IntPtr cache;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtable(_automation)[AutomationCreateCacheRequest])(_automation, &cache), "CreateCacheRequest");
            foreach (int property in (ReadOnlySpan<int>)[BoundingRectangle, VerticalPercent, VerticalViewSize])
            {
                Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtable(cache)[CacheAddProperty])(cache, property), "AddProperty");
            }
            _cache = cache;
        }
    }

    /// <summary>Gli elementi della finestra che dichiarano di poter scorrere in verticale. Vuoto se il programma non risponde.</summary>
    public static List<UiScrollable> FindVerticallyScrollable(IntPtr window)
    {
        EnsureCreated();
        var result = new List<UiScrollable>();
        IntPtr root = IntPtr.Zero, array = IntPtr.Zero;
        try
        {
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Vtable(_automation)[AutomationElementFromHandle])(_automation, window, &root) < 0
                || root == IntPtr.Zero) return result;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr, IntPtr, IntPtr*, int>)Vtable(root)[ElementFindAllBuildCache])(
                    root, TreeScopeDescendants, _condition, _cache, &array) < 0 || array == IntPtr.Zero) return result;

            int length;
            if (((delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtable(array)[ArrayGetLength])(array, &length) < 0) return result;
            for (int i = 0; i < length; i++)
            {
                IntPtr element;
                if (((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)Vtable(array)[ArrayGetElement])(array, i, &element) < 0 || element == IntPtr.Zero) continue;
                var handle = new ComHandle(element);
                if (CachedBounds(element) is { } bounds && CachedDouble(element, VerticalPercent) is { } percent && CachedDouble(element, VerticalViewSize) is { } view)
                {
                    result.Add(new UiScrollable(handle, bounds, percent, view));
                }
                else
                {
                    handle.Dispose();
                }
            }
            return result;
        }
        finally
        {
            Release(array);
            Release(root);
        }
    }

    /// <summary>Posizione e parte visibile adesso, in percentuale; null se l'elemento non c'è più o il programma non risponde.</summary>
    public static (double Percent, double ViewSize)? ReadScroll(ComHandle element) => WithPattern(element, pattern =>
    {
        double percent, view;
        if (((delegate* unmanaged[Stdcall]<IntPtr, double*, int>)Vtable(pattern)[ScrollGetVerticalPercent])(pattern, &percent) < 0) return null;
        if (((delegate* unmanaged[Stdcall]<IntPtr, double*, int>)Vtable(pattern)[ScrollGetVerticalViewSize])(pattern, &view) < 0) return null;
        return ((double, double)?)(percent, view);
    });

    /// <summary>Porta l'elemento alla percentuale data (0 = inizio, 100 = fine).</summary>
    public static bool SetScroll(ComHandle element, double percent) => WithPattern(element, pattern =>
        ((delegate* unmanaged[Stdcall]<IntPtr, double, double, int>)Vtable(pattern)[ScrollSetPercent])(pattern, NoScroll, Math.Clamp(percent, 0, 100)) >= 0);

    private static T? WithPattern<T>(ComHandle element, Func<IntPtr, T?> use)
    {
        bool added = false;
        IntPtr pattern = IntPtr.Zero;
        try
        {
            element.DangerousAddRef(ref added);
            IntPtr e = element.DangerousGetHandle();
            fixed (Guid* iid = &IidScrollPattern)
            {
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, IntPtr*, int>)Vtable(e)[ElementGetCurrentPatternAs])(e, ScrollPatternId, iid, &pattern);
                return hr < 0 || pattern == IntPtr.Zero ? default : use(pattern);
            }
        }
        finally
        {
            Release(pattern);
            if (added) element.DangerousRelease();
        }
    }

    private static double? CachedDouble(IntPtr element, int property)
    {
        Variant value = default;
        if (((delegate* unmanaged[Stdcall]<IntPtr, int, Variant*, int>)Vtable(element)[ElementGetCachedPropertyValue])(element, property, &value) < 0) return null;
        if (value.Type == VtDouble) return BitConverter.Int64BitsToDouble(value.Value);
        VariantClear(&value);
        return null;
    }

    private static Rectangle? CachedBounds(IntPtr element)
    {
        Variant value = default;
        if (((delegate* unmanaged[Stdcall]<IntPtr, int, Variant*, int>)Vtable(element)[ElementGetCachedPropertyValue])(element, BoundingRectangle, &value) < 0) return null;
        RECT rect;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Variant, RECT*, int>)Vtable(_automation)[AutomationVariantToRect])(_automation, value, &rect);
        VariantClear(&value);
        return hr < 0 ? null : rect.ToRectangle();
    }
}
