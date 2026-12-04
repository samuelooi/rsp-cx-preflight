using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;
using CxPreflight.Core;
using CxPreflight.Core.Project;

namespace CxPreflight.Addin
{
    /// <summary>
    /// K-46, K-47: the model's copy of the project's optional parameters, kept with an extensible
    /// storage schema on one DataStorage element. The master is the cxproject file; Preflight flags
    /// a model whose copy differs and offers to update it.
    /// </summary>
    internal static class OptionalStore
    {
        private static readonly Guid SchemaId = new Guid("3f8d2b61-9c4e-4a7d-8e15-6b2c0a94d7f3");
        private const string StorageName = "CX Preflight optional parameters";

        private static Schema GetSchema()
        {
            Schema? s = Schema.Lookup(SchemaId);
            if (s != null) return s;
            var b = new SchemaBuilder(SchemaId);
            b.SetSchemaName("CxPreflightOptional");
            b.SetDocumentation("CX Preflight: the project's optional parameters (K-46, K-47), names joined by |.");
            b.SetReadAccessLevel(AccessLevel.Public);
            b.SetWriteAccessLevel(AccessLevel.Public);
            b.AddSimpleField("Names", typeof(string));
            b.AddSimpleField("SavedBy", typeof(string));
            b.AddSimpleField("SavedAt", typeof(string));
            return b.Finish();
        }

        private static DataStorage? Find(Document doc, Schema s) =>
            new FilteredElementCollector(doc).OfClass(typeof(DataStorage)).Cast<DataStorage>()
                .FirstOrDefault(d => { try { return d.GetEntity(s).IsValid(); } catch (Exception) { return false; } });

        /// <summary>The model's copy as <see cref="CxProject.OptionalKeyOf"/>; null when the model holds none.</summary>
        public static string? Read(Document doc)
        {
            try
            {
                Schema? s = Schema.Lookup(SchemaId);
                if (s == null) return null;
                DataStorage? ds = Find(doc, s);
                if (ds == null) return null;
                return ds.GetEntity(s).Get<string>("Names") ?? "";
            }
            catch (Exception) { return null; }
        }

        /// <summary>Writes the project's list into the model, in one transaction.</summary>
        public static FixResult Write(Document doc, string key)
        {
            if (doc.IsReadOnly) return FixResult.Info("The model is read-only.");
            try
            {
                using (var t = new Transaction(doc, "CX Preflight: update optional parameters"))
                {
                    t.Start();
                    Schema s = GetSchema();
                    DataStorage ds = Find(doc, s) ?? DataStorage.Create(doc);
                    if (Fixes.OwnedByOther(doc, ds.Id)) { t.RollBack(); return FixResult.Info("Someone else owns the storage element. Ask them to sync, then try again."); }
                    try { ds.Name = StorageName; } catch (Exception) { }
                    var ent = new Entity(s);
                    ent.Set("Names", key);
                    ent.Set("SavedBy", Environment.UserName);
                    ent.Set("SavedAt", DateTime.Now.ToString("s"));
                    ds.SetEntity(ent);
                    t.Commit();
                }
                int n = key.Length == 0 ? 0 : key.Split('|').Length;
                return new FixResult { Changed = true, Message = n == 0 ? "Cleared the optional parameters in this model." : $"This model now has the project's {n} optional parameters." };
            }
            catch (Exception ex) { return FixResult.Info("Couldn't update: " + ex.Message); }
        }
    }
}
