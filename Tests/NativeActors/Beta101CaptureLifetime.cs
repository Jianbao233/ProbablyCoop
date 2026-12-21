using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

// Exercise the candidate's own capture and retirement logic with real item
// types. No store, renderer, save file or network session is constructed.
internal static class Beta101CaptureLifetime
{
    private const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    internal static void Run(Type worldType, Type modelType)
    {
        var world = RuntimeHelpers.GetUninitializedObject(worldType);
        FieldInfo Field(string name) => worldType.GetField(name, Instance)!;
        object Initialize(string name)
        {
            var field = Field(name);
            var instance = Activator.CreateInstance(field.FieldType)!;
            field.SetValue(world, instance);
            return instance;
        }

        var names = (IDictionary)Initialize("capturedItemNames");
        var tips = (IDictionary)Initialize("captureTooltips");
        var placeholder = Activator.CreateInstance(tips.GetType().GetGenericArguments()[1]);
        var prepare = worldType.GetMethod("PrepareCaptureTooltips", Instance)!;
        static GameItem Row()
        {
            var item = (GameItem)RuntimeHelpers.GetUninitializedObject(typeof(GameItemElement));
            item.state = new TagSystem();
            item.modifiedState = new TagSystem();
            item.itemFeatures = new List<ItemFeature>();
            item.identifier = "test_item";
            return item;
        }
        void Capture(GameItem item)
        {
            // Mark its tooltip as already evaluated to avoid entering Unity UI.
            tips.Add(item, placeholder);
            prepare.Invoke(world, new object[] { item });
            tips.Clear();
        }

        Field("nativeFullCapture").SetValue(world, true);
        for (int i = 0; i < 2000; i++) Capture(Row());
        Check(names.Count == 0, "full capture kept retired item references");
        Field("nativeFullCapture").SetValue(world, false);
        var one = Row();
        Capture(one);
        Field("refreshItemNames").SetValue(world, false);
        Capture(one);
        Check(names.Count == 1 && !(bool)Field("refreshItemNames").GetValue(world)!, "unchanged name was invalidated");
        one.identifier = "replacement";
        Capture(one);
        Check((bool)Field("refreshItemNames").GetValue(world)!, "changed item identifier was ignored");

        var audit = (ICollection)Initialize("auditQueue");
        Initialize("queuedForAudit");
        ((IDictionary)Initialize("captureRoots")).Add(one, null);
        foreach (var dense in new[] { true, false, true })
        {
            Field("denseTooltips").SetValue(world, dense);
            worldType.GetMethod("ResetStockAudit", Instance)!.Invoke(world, null);
            Check(audit.Count == (dense ? 1 : 0), "audit did not release or reseed retained roots");
        }

        var model = Activator.CreateInstance(modelType)!;
        var objects = (Dictionary<uint, object>)modelType.GetField("Objects", Instance)!.GetValue(model)!;
        var seen = (HashSet<uint>)modelType.GetField("Seen", Instance)!.GetValue(model)!;
        var sweep = modelType.GetMethod("Sweep", Instance)!;
        for (uint id = 1; id <= 834; id++) { objects.Add(id, new object()); seen.Add(id); }
        sweep.Invoke(model, new object[] { true });
        Check(objects.Count == 834, "lost a live replica");
        objects.Add(835, objects[1]);
        // Equal counts need not mean equal keys. A prepared ID can be absent.
        seen.Add(836);
        sweep.Invoke(model, new object[] { true });
        Check(objects.Count == 834 && objects.ContainsKey(1) && !objects.ContainsKey(835), "replica alias sweep");
        Console.WriteLine("PASS 101 full and incremental item names, dense audit transition and replica aliases");
    }

    private static void Check(bool ok, string error)
    {
        if (!ok) throw new InvalidOperationException(error);
    }
}
