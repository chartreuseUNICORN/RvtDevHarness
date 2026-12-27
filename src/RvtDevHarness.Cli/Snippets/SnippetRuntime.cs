namespace RvtDevHarness.Cli.Snippets
{
    /// <summary>
    /// The C# source that is compiled INTO every snippet assembly beside the agent's code. It runs the snippet,
    /// records what Revit objected to and reports whether the change was kept.
    ///
    /// It is source text, not a referenced assembly, because a hot-loaded impl may reference only the Revit API
    /// and the BCL (design §12). Every type is written with <c>global::</c> so that no <c>--using</c> can change
    /// what a name means here. Nothing in it is a control: the gate, the sandboxes and the guard stay in the shim.
    ///
    /// How a result travels to the CLI without a Protocol or shim change:
    /// <list type="bullet">
    /// <item>success with something to report: an envelope dictionary (<see cref="SnippetFeedback.EnvelopeKey"/>),
    /// which the shim serializes into the ordinary result message;</item>
    /// <item>any failure: a thrown exception whose <c>ToString()</c> ends with
    /// <see cref="SnippetFeedback.DetailsMarker"/> and one line of JSON, so the shim, its log and an older CLI all see
    /// a failed run;</item>
    /// <item>a preview Revit refused: the <see cref="SnippetWrapper.RefusedPrefix"/> string the kernel matches.</item>
    /// </list>
    /// </summary>
    internal static class SnippetRuntime
    {
        internal const string Source = @"
    internal sealed class __SnippetFailedException : global::System.Exception
    {
        private readonly string _original;
        private readonly string _details;

        public __SnippetFailedException(string message, string original, string details) : base(message)
        {
            _original = original;
            _details = details;
        }

        public override string ToString() { return _original + ""\n" + SnippetFeedback.DetailsMarker + @""" + _details; }
    }

    internal sealed class __Failure
    {
        public string Severity;
        public string Code;
        public string Message;
        public string Transaction;
        public int Count;
        public global::System.Collections.Generic.List<long> Ids = new global::System.Collections.Generic.List<long>();

        public bool IsError { get { return Severity == ""error""; } }

        public global::System.Collections.Generic.Dictionary<string, object> ToMap()
        {
            return new global::System.Collections.Generic.Dictionary<string, object>
            {
                { ""severity"", Severity }, { ""code"", Code }, { ""message"", Message },
                { ""transaction"", Transaction }, { ""element_ids"", Ids }, { ""count"", (long)Count },
            };
        }
    }

    internal sealed class __SnippetRunner : global::Autodesk.Revit.DB.IFailuresPreprocessor
    {
        private const int MaxFailures = 50;
        private const int MaxIds = 50;

        private readonly global::Autodesk.Revit.UI.UIApplication _app;
        private readonly bool _preview;
        private readonly string _transaction;
        private readonly bool _rollBackOnWarning;

        private readonly global::System.Collections.Generic.List<__Failure> _failures = new global::System.Collections.Generic.List<__Failure>();
        private readonly global::System.Collections.Generic.List<string> _kept = new global::System.Collections.Generic.List<string>();
        private int _total;
        private bool _ownTransaction;
        private bool _rolledBack;
        private bool _watching;

        /// The document whose changes the shim undoes after a preview; null when nothing is undone.
        private global::Autodesk.Revit.DB.Document _previewed;

        public __SnippetRunner(global::Autodesk.Revit.UI.UIApplication app, bool preview, string transaction, bool rollBackOnWarning)
        {
            _app = app;
            _preview = preview;
            _transaction = transaction;
            _rollBackOnWarning = rollBackOnWarning;
        }

        public object Run(global::System.Func<global::Autodesk.Revit.UI.UIApplication, global::Autodesk.Revit.UI.UIDocument, global::Autodesk.Revit.DB.Document, object> body)
        {
            object value = null;
            string message = null;
            string original = null;
            var committed = false;

            var application = _app.Application;
            try
            {
                var uidoc = _app.ActiveUIDocument;
                var doc = uidoc == null ? null : uidoc.Document;
                _previewed = _preview ? doc : null;
                Watch(application);

                if (_transaction == null)
                {
                    // Lazy results run here, while the runner is still listening: they can hold code that edits the model.
                    value = Materialize(body(_app, uidoc, doc), 0);
                }
                else
                {
                    if (doc == null) throw new global::System.InvalidOperationException(""No active document for --transaction."");
                    using (var t = new global::Autodesk.Revit.DB.Transaction(doc, _transaction))
                    {
                        var opts = t.GetFailureHandlingOptions();
                        opts.SetClearAfterRollback(true);
                        if (_preview) opts.SetDelayedMiniWarnings(false);
                        opts.SetFailuresPreprocessor(this);
                        t.SetFailureHandlingOptions(opts);

                        var started = t.Start();
                        if (started != global::Autodesk.Revit.DB.TransactionStatus.Started)
                        {
                            throw new global::System.InvalidOperationException(""Revit did not start the transaction (status "" + started + "")."");
                        }

                        _ownTransaction = true;
                        try
                        {
                            value = Materialize(body(_app, uidoc, doc), 0);
                        }
                        catch (global::System.Exception ex)
                        {
                            // Recorded BEFORE the rollback: Revit can throw its own SEHException while it rolls back,
                            // which would otherwise replace the error the agent needs to see.
                            Describe(ex, ref message, ref original);
                        }

                        if (message != null)
                        {
                            _rolledBack = true;
                            try { t.RollBack(); } catch (global::System.Exception) { }
                        }
                        else
                        {
                            var status = t.Commit();
                            committed = status == global::Autodesk.Revit.DB.TransactionStatus.Committed;
                            if (!committed)
                            {
                                _rolledBack = true;
                                message = ""Revit did not keep transaction '"" + _transaction + ""' (status "" + status + "")"" + FirstReason();
                            }
                        }
                        _ownTransaction = false;
                    }
                }
            }
            catch (global::System.Exception ex)
            {
                if (message == null) { _rolledBack = _rolledBack || (_transaction != null && !committed); Describe(ex, ref message, ref original); }
            }
            finally
            {
                _ownTransaction = false;
                Unwatch(application);
            }

            // A transaction the snippet opened itself: Revit rolled it back, but the snippet may not have looked.
            if (message == null && _rolledBack) message = ""Revit did not keep a transaction this snippet opened"" + FirstReason();

            var change = _kept.Count > 0 || (committed && !_watching && !_preview) ? ""kept"" : _rolledBack ? ""rolled_back"" : ""none"";
            _failures.Sort((x, y) => x.IsError == y.IsError ? 0 : x.IsError ? -1 : 1);

            if (message != null)
            {
                if (_preview && original == null) return RefusedText(change);
                throw new __SnippetFailedException(message, original ?? message, ToJson(Report(change, null, original != null)));
            }

            if (value == null && _transaction != null) value = ""ok"";
            if (_preview && _failures.Count == 0 && _kept.Count == 0) return value;
            return Report(change, value, false);
        }

        // ---- what Revit objected to ----

        public global::Autodesk.Revit.DB.FailureProcessingResult PreprocessFailures(global::Autodesk.Revit.DB.FailuresAccessor a)
        {
            return Process(a, true);
        }

        private void OnFailuresProcessing(object sender, global::Autodesk.Revit.DB.Events.FailuresProcessingEventArgs e)
        {
            var a = e.GetFailuresAccessor();
            // The snippet's own transaction already went through PreprocessFailures; do not count it twice.
            if (_ownTransaction && a.GetTransactionName() == _transaction) return;
            if (Process(a, false) == global::Autodesk.Revit.DB.FailureProcessingResult.ProceedWithRollBack)
            {
                e.SetProcessingResult(global::Autodesk.Revit.DB.FailureProcessingResult.ProceedWithRollBack);
            }
        }

        private global::Autodesk.Revit.DB.FailureProcessingResult Process(global::Autodesk.Revit.DB.FailuresAccessor a, bool own)
        {
            var rollBack = false;
            var name = a.GetTransactionName();
            foreach (var m in a.GetFailureMessages())
            {
                var severity = m.GetSeverity();
                if (severity == global::Autodesk.Revit.DB.FailureSeverity.None) continue;
                var warning = severity == global::Autodesk.Revit.DB.FailureSeverity.Warning;
                Record(warning ? ""warning"" : ""error"", m, name);
                if (!warning || _rollBackOnWarning) rollBack = true;
                else if (_preview && own) a.DeleteWarning(m);
            }
            if (!rollBack) return global::Autodesk.Revit.DB.FailureProcessingResult.Continue;

            // Without this Revit shows the failures in a dialog, which blocks every request.
            var o = a.GetFailureHandlingOptions();
            o.SetClearAfterRollback(true);
            a.SetFailureHandlingOptions(o);
            _rolledBack = true;
            return global::Autodesk.Revit.DB.FailureProcessingResult.ProceedWithRollBack;
        }

        private void Record(string severity, global::Autodesk.Revit.DB.FailureMessageAccessor m, string transaction)
        {
            _total++;
            var text = m.GetDescriptionText();
            var code = m.GetFailureDefinitionId().Guid.ToString();
            __Failure found = null;
            foreach (var f in _failures)
            {
                if (f.Severity == severity && f.Code == code && f.Message == text && f.Transaction == transaction) { found = f; break; }
            }
            if (found == null)
            {
                found = new __Failure { Severity = severity, Code = code, Message = text, Transaction = transaction };
                if (_failures.Count >= MaxFailures)
                {
                    // An error always has a place: it is the reason the change was not kept.
                    var spare = severity == ""error"" ? _failures.FindLastIndex(f => !f.IsError) : -1;
                    if (spare < 0) return;
                    _failures.RemoveAt(spare);
                }
                _failures.Add(found);
            }
            found.Count++;
            foreach (var id in m.GetFailingElementIds())
            {
#if R23
                long n = id.IntegerValue;
#else
                long n = id.Value;
#endif
                if (found.Ids.Count < MaxIds && !found.Ids.Contains(n)) found.Ids.Add(n);
            }
        }

        private string FirstReason()
        {
            foreach (var f in _failures) { if (f.IsError) return "": "" + f.Message; }
            return _failures.Count > 0 ? "" because of a warning, as asked: "" + _failures[0].Message : ""."";
        }

        // ---- whether the change was kept ----

        private void Watch(global::Autodesk.Revit.ApplicationServices.Application application)
        {
            application.FailuresProcessing += OnFailuresProcessing;
            application.DocumentChanged += OnDocumentChanged;
            _watching = true;
        }

        private void Unwatch(global::Autodesk.Revit.ApplicationServices.Application application)
        {
            try { application.FailuresProcessing -= OnFailuresProcessing; } catch (global::System.Exception) { }
            try { application.DocumentChanged -= OnDocumentChanged; } catch (global::System.Exception) { }
        }

        private void OnDocumentChanged(object sender, global::Autodesk.Revit.DB.Events.DocumentChangedEventArgs e)
        {
            if (_previewed != null && _previewed.Equals(e.GetDocument())) return;
            var names = e.GetTransactionNames();
            if (e.Operation == global::Autodesk.Revit.DB.Events.UndoOperation.TransactionCommitted)
            {
                if (e.GetAddedElementIds().Count + e.GetModifiedElementIds().Count + e.GetDeletedElementIds().Count > 0) _kept.AddRange(names);
            }
            else if (e.Operation == global::Autodesk.Revit.DB.Events.UndoOperation.TransactionGroupRolledBack ||
                     e.Operation == global::Autodesk.Revit.DB.Events.UndoOperation.TransactionUndone)
            {
                foreach (var name in names) _kept.Remove(name);
            }
        }

        // ---- reporting ----

        private static void Describe(global::System.Exception ex, ref string message, ref string original)
        {
            message = ex.GetType().Name + "": "" + ex.Message;
            original = ex.ToString();
        }

        private global::System.Collections.Generic.Dictionary<string, object> Report(string change, object value, bool threw)
        {
            var list = new global::System.Collections.Generic.List<object>();
            foreach (var f in _failures) list.Add(f.ToMap());
            var map = new global::System.Collections.Generic.Dictionary<string, object>
            {
                { """ + SnippetFeedback.EnvelopeKey + @""", 1L }, { ""change"", change }, { ""failures"", list }, { ""total"", (long)_total }, { ""threw"", threw },
            };
            if (value != null) map[""result""] = value;
            return map;
        }

        private string RefusedText(string change)
        {
            var parts = new global::System.Collections.Generic.List<string>();
            foreach (var f in _failures)
            {
                parts.Add((f.IsError ? ""Error: "" : ""Warning: "") + f.Message + "" ["" + string.Join("","", f.Ids) + ""]"");
            }
            parts.Add(""" + SnippetFeedback.DetailsMarker + @""" + ToJson(Report(change, null, false)));
            return """ + SnippetWrapper.RefusedPrefix + @" "" + string.Join("" | "", parts);
        }

        /// Runs lazy sequences now, so an exception inside one is reported instead of being printed as a type name.
        internal static object Materialize(object value, int depth)
        {
            if (value == null || value is string || depth >= 14) return value;
            var map = value as global::System.Collections.IDictionary;
            if (map != null)
            {
                var copy = new global::System.Collections.Generic.Dictionary<string, object>();
                foreach (global::System.Collections.DictionaryEntry entry in map)
                {
                    copy[global::System.Convert.ToString(entry.Key)] = Materialize(entry.Value, depth + 1);
                }
                return copy;
            }
            var items = value as global::System.Collections.IEnumerable;
            if (items == null || IsGenericDictionary(value)) return value;
            var list = new global::System.Collections.Generic.List<object>();
            foreach (var item in items) list.Add(Materialize(item, depth + 1));
            return list;
        }

        private static bool IsGenericDictionary(object value)
        {
            foreach (var i in value.GetType().GetInterfaces())
            {
                if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(global::System.Collections.Generic.IDictionary<,>)) return true;
            }
            return false;
        }

        private static string ToJson(object value)
        {
            var sb = new global::System.Text.StringBuilder();
            Write(sb, value);
            return sb.ToString();
        }

        private static void Write(global::System.Text.StringBuilder sb, object value)
        {
            var map = value as global::System.Collections.Generic.Dictionary<string, object>;
            if (value == null) sb.Append(""null"");
            else if (value is bool) sb.Append((bool)value ? ""true"" : ""false"");
            else if (value is long) sb.Append(((long)value).ToString(global::System.Globalization.CultureInfo.InvariantCulture));
            else if (value is string) Quote(sb, (string)value);
            else if (map != null)
            {
                var comma = ""{"";
                foreach (var pair in map) { sb.Append(comma); Quote(sb, pair.Key); sb.Append(':'); Write(sb, pair.Value); comma = "",""; }
                sb.Append('}');
            }
            else
            {
                sb.Append('[');
                var first = true;
                foreach (var item in (global::System.Collections.IEnumerable)value) { if (!first) sb.Append(','); first = false; Write(sb, item); }
                sb.Append(']');
            }
        }

        private static void Quote(global::System.Text.StringBuilder sb, string text)
        {
            sb.Append('""');
            foreach (var c in text)
            {
                // Everything unusual is escaped, and so is '|': the core splits a refusal on it.
                if (c < ' ' || c > '~' || c == '""' || c == '\\' || c == '|') sb.Append(""\\u"").Append(((int)c).ToString(""x4""));
                else sb.Append(c);
            }
            sb.Append('""');
        }
    }
";
    }
}
