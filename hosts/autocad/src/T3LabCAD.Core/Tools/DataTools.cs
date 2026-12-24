using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using AcRx = Autodesk.AutoCAD.Runtime;
using static T3LabCAD.Core.Sch;

namespace T3LabCAD.Core
{
    /// <summary>
    /// Data that rides with the drawing, read / write / overwrite / delete: key-value records on entities or on the drawing
    /// (xrecords in an extension / named-objects dictionary, values kept as JSON text), xdata of a registered app, and the
    /// drawing properties (DWGPROPS: title, subject, author, keywords, comments and custom properties).
    /// </summary>
    internal static class DataTools
    {
        /// <summary>Our dictionary: T3Lab data never mixes with other apps' records.</summary>
        const string DictName = "T3LAB_DATA";

        public static void Register()
        {
            Registry.Add("entity_data", "Read / write data on entities or the drawing", ToolKind.Write,
                "Key / value data stored inside the drawing (survives save, invisible on screen). target=entities (handles) or " +
                "drawing. action=get (keys, or all), set (values {key: any JSON}: writes or overwrites), delete (keys, or all with " +
                "all=true). xdata=APPNAME works on that application's xdata instead (get / set values [text or numbers] / delete); " +
                "the app is registered if missing. One undo step.",
                ObjR("action",
                    P("action", Enum("What to do", "get", "set", "delete")),
                    P("target", Enum("Where (default entities when handles are given, else drawing)", "entities", "drawing")),
                    Handles,
                    P("keys", Strs("get / delete: these keys (default all)")),
                    P("values", ObjAny("set: key -> value (text, number, true/false, list or object)")),
                    P("all", Bool("delete: every key")),
                    P("xdata", Str("Work on the xdata of this registered application instead")),
                    P("list", "{'type':'array','items':{},'description':'xdata set: the values, text or numbers'}")),
                EntityData, preview: true);

            Registry.Add("drawing_properties", "Drawing properties (DWGPROPS)", ToolKind.Write,
                "The drawing's own properties, as in DWGPROPS. action=get; set (title, subject, author, keywords, comments, " +
                "last_saved_by, hyperlink_base, and custom {name: text}: adds or overwrites); delete (custom: names).",
                ObjR("action",
                    P("action", Enum("What to do", "get", "set", "delete")),
                    P("title", Str("Title")), P("subject", Str("Subject")), P("author", Str("Author")),
                    P("keywords", Str("Keywords")), P("comments", Str("Comments")), P("last_saved_by", Str("Last saved by")),
                    P("hyperlink_base", Str("Hyperlink base")),
                    P("custom", ObjAny("set: custom property name -> text")),
                    P("names", Strs("delete: custom property names"))),
                DrawingProperties);
        }

        // ---------------------------------------------------------------- entity_data

        static object EntityData(ToolContext c, Args a)
        {
            string action = a.ReqStr("action").ToLowerInvariant();
            List<string> handles = a.Strs("handles");
            string target = a.Str("target") ?? (handles.Count > 0 ? "entities" : "drawing");
            string app = a.Str("xdata");
            var rows = new List<object>();
            if (target == "drawing")
            {
                if (app != null) throw new ToolError("xdata lives on entities: give handles.");
                rows.Add(Records(c, c.Db.NamedObjectsDictionaryId, action, a, "drawing"));
            }
            else
            {
                if (handles.Count == 0) throw new ToolError("target=entities needs handles.");
                foreach (string h in handles)
                {
                    try
                    {
                        var obj = (DBObject)c.Tr.GetObject(Acad.Id(c.Db, h), action == "get" ? OpenMode.ForRead : OpenMode.ForWrite);
                        if (app != null) rows.Add(XData(c, obj, h, app, action, a));
                        else
                        {
                            if (obj.ExtensionDictionary.IsNull)
                            {
                                if (action != "set") { rows.Add(new Dictionary<string, object> { ["handle"] = h, ["data"] = new Dictionary<string, object>() }); continue; }
                                obj.CreateExtensionDictionary();
                            }
                            rows.Add(Records(c, obj.ExtensionDictionary, action, a, h));
                        }
                    }
                    catch (ToolError te) { rows.Add(new Dictionary<string, object> { ["handle"] = h, ["error"] = te.Message }); }
                    catch (AcRx.Exception ae) { rows.Add(new Dictionary<string, object> { ["handle"] = h, ["error"] = "AutoCAD error " + ae.ErrorStatus }); }
                }
            }
            return new Dictionary<string, object> { ["action"] = action, ["target"] = target, ["rows"] = rows };
        }

        /// <summary>Our sub-dictionary of a dictionary (created for set), its xrecords as key -> JSON value.</summary>
        static Dictionary<string, object> Records(ToolContext c, ObjectId parentId, string action, Args a, string label)
        {
            var parent = (DBDictionary)c.Tr.GetObject(parentId, action == "get" ? OpenMode.ForRead : OpenMode.ForWrite);
            var row = new Dictionary<string, object> { [label == "drawing" ? "target" : "handle"] = label };
            DBDictionary ours = null;
            if (parent.Contains(DictName)) ours = (DBDictionary)c.Tr.GetObject(parent.GetAt(DictName), action == "get" ? OpenMode.ForRead : OpenMode.ForWrite);
            else if (action == "set")
            {
                ours = new DBDictionary();
                parent.SetAt(DictName, ours);
                c.Tr.AddNewlyCreatedDBObject(ours, true);
            }
            List<string> keys = a.Strs("keys");
            switch (action)
            {
                case "get":
                {
                    var data = new Dictionary<string, object>();
                    if (ours != null)
                        foreach (DBDictionaryEntry e in ours)
                            if (keys.Count == 0 || keys.Contains(e.Key, StringComparer.OrdinalIgnoreCase))
                                data[e.Key] = ReadRecord((Xrecord)c.Tr.GetObject(e.Value, OpenMode.ForRead));
                    row["data"] = data;
                    break;
                }
                case "set":
                {
                    if (!(a.Raw("values") is IDictionary values) || values.Count == 0) throw new ToolError("set needs values {key: value}.");
                    var written = new List<object>();
                    foreach (DictionaryEntry kv in values)
                    {
                        string key = Convert.ToString(kv.Key);
                        Acad.ValidateName(key, "key");
                        var rec = new Xrecord { Data = new ResultBuffer(new TypedValue((int)DxfCode.Text, Json.Write(kv.Value))) };
                        if (ours.Contains(key))
                        {
                            var old = (Xrecord)c.Tr.GetObject(ours.GetAt(key), OpenMode.ForWrite);
                            old.Data = rec.Data;
                            rec.Dispose();
                        }
                        else
                        {
                            ours.SetAt(key, rec);
                            c.Tr.AddNewlyCreatedDBObject(rec, true);
                        }
                        written.Add(key);
                    }
                    row["written"] = written;
                    break;
                }
                case "delete":
                {
                    var removed = new List<object>();
                    if (ours != null)
                    {
                        List<string> names = a.Bool("all", false) ? ours.Cast<DBDictionaryEntry>().Select(e => e.Key).ToList() : keys;
                        if (names.Count == 0) throw new ToolError("delete needs keys, or all=true.");
                        foreach (string k in names)
                        {
                            if (!ours.Contains(k)) continue;
                            c.Tr.GetObject(ours.GetAt(k), OpenMode.ForWrite).Erase();
                            removed.Add(k);
                        }
                    }
                    row["deleted"] = removed;
                    break;
                }
                default: throw new ToolError("Unknown action " + action);
            }
            return row;
        }

        static object ReadRecord(Xrecord rec)
        {
            TypedValue[] values = rec.Data?.AsArray() ?? new TypedValue[0];
            if (values.Length == 1 && values[0].TypeCode == (int)DxfCode.Text)
            {
                string text = Convert.ToString(values[0].Value);
                try { return Json.Parse(text); }
                catch (Exception) { return text; }   // a record another tool wrote as plain text
            }
            return values.Select(v => v.Value is string || v.Value is double || v.Value is int || v.Value is short ? v.Value : Convert.ToString(v.Value)).ToList();
        }

        static Dictionary<string, object> XData(ToolContext c, DBObject obj, string handle, string app, string action, Args a)
        {
            Acad.ValidateName(app, "xdata application");
            var row = new Dictionary<string, object> { ["handle"] = handle, ["app"] = app };
            switch (action)
            {
                case "get":
                {
                    ResultBuffer rb = obj.GetXDataForApplication(app);
                    row["values"] = rb == null ? new List<object>() : rb.AsArray().Skip(1).Select(v => v.Value is string || v.Value is double || v.Value is int || v.Value is short ? v.Value : Convert.ToString(v.Value)).ToList();
                    break;
                }
                case "set":
                {
                    var table = (RegAppTable)c.Tr.GetObject(c.Db.RegAppTableId, OpenMode.ForRead);
                    if (!table.Has(app))
                    {
                        table.UpgradeOpen();
                        var rec = new RegAppTableRecord { Name = app };
                        table.Add(rec);
                        c.Tr.AddNewlyCreatedDBObject(rec, true);
                    }
                    var items = new List<TypedValue> { new TypedValue((int)DxfCode.ExtendedDataRegAppName, app) };
                    foreach (object v in a.List("list") ?? throw new ToolError("xdata set needs list: the values."))
                    {
                        if (v is string s) items.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, s));
                        else if (v is bool b) items.Add(new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)(b ? 1 : 0)));
                        else if (v is int || v is long) items.Add(new TypedValue((int)DxfCode.ExtendedDataInteger32, Convert.ToInt32(v)));
                        else if (v != null && double.TryParse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d))
                            items.Add(new TypedValue((int)DxfCode.ExtendedDataReal, d));
                        else items.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, Convert.ToString(v)));
                    }
                    using (var rb = new ResultBuffer(items.ToArray())) obj.XData = rb;
                    row["written"] = items.Count - 1;
                    break;
                }
                case "delete":
                    using (var rb = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, app))) obj.XData = rb;   // app name alone = remove
                    row["deleted"] = true;
                    break;
                default: throw new ToolError("Unknown action " + action);
            }
            return row;
        }

        // ---------------------------------------------------------------- drawing_properties

        static Dictionary<string, object> Read(DatabaseSummaryInfo i)
        {
            var custom = new Dictionary<string, object>();
            IDictionaryEnumerator en = i.CustomProperties;
            while (en.MoveNext()) custom[Convert.ToString(en.Key)] = Convert.ToString(en.Value);
            return new Dictionary<string, object>
            {
                ["title"] = i.Title, ["subject"] = i.Subject, ["author"] = i.Author, ["keywords"] = i.Keywords, ["comments"] = i.Comments,
                ["last_saved_by"] = i.LastSavedBy, ["hyperlink_base"] = i.HyperlinkBase, ["custom"] = custom,
            };
        }

        static object DrawingProperties(ToolContext c, Args a)
        {
            string action = a.ReqStr("action").ToLowerInvariant();
            if (action == "get") return Read(c.Db.SummaryInfo);
            var b = new DatabaseSummaryInfoBuilder(c.Db.SummaryInfo);
            if (action == "set")
            {
                if (a.Has("title")) b.Title = a.Str("title");
                if (a.Has("subject")) b.Subject = a.Str("subject");
                if (a.Has("author")) b.Author = a.Str("author");
                if (a.Has("keywords")) b.Keywords = a.Str("keywords");
                if (a.Has("comments")) b.Comments = a.Str("comments");
                if (a.Has("last_saved_by")) b.LastSavedBy = a.Str("last_saved_by");
                if (a.Has("hyperlink_base")) b.HyperlinkBase = a.Str("hyperlink_base");
                if (a.Raw("custom") is IDictionary custom)
                    foreach (DictionaryEntry kv in custom)
                    {
                        string key = Convert.ToString(kv.Key);
                        if (b.CustomPropertyTable.Contains(key)) b.CustomPropertyTable[key] = Convert.ToString(kv.Value);
                        else b.CustomPropertyTable.Add(key, Convert.ToString(kv.Value));
                    }
            }
            else if (action == "delete")
            {
                List<string> names = a.Strs("names");
                if (names.Count == 0) throw new ToolError("delete needs names (custom properties).");
                foreach (string n in names) b.CustomPropertyTable.Remove(n);
            }
            else throw new ToolError("Unknown action " + action);
            c.Db.SummaryInfo = b.ToDatabaseSummaryInfo();
            return Read(c.Db.SummaryInfo);
        }
    }
}
