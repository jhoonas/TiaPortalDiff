// Readable text for the networks of LAD/FBD blocks, so that changes can be compared as code
// instead of XML. In the exported XML every element has an internal number (UId) that runs
// through the network, so one inserted element renumbers everything after it; the text
// below doesn't contain those numbers.
//
//   SCL networks (StructuredText): the SCL source text, rebuilt token by token.
//   FBD networks (FlgNet):         one SCL-like statement per output, e.g.
//                                    "Motor".Run := ("Start" OR "Motor".Run) AND NOT "Stop";
//                                    IF #Enable THEN "Count" := "Count" + 1; END_IF;
//                                    "Timers".Delay(IN := #Request, PT := T#5s, Q => #Ready);
//
// Anything this code doesn't recognise makes it return null, and the network stays XML.
// LAD networks (contacts and power rail) also stay XML.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaPortalDiff
{
    static class NetworkText
    {
        // Text lines for the content of a NetworkSource element, or null to keep the XML.
        public static List<string> Lines(XElement source)
        {
            try
            {
                switch (source.Name.LocalName)
                {
                    case "StructuredText": return Scl.Lines(source);
                    case "FlgNet": return new Fbd(source).Lines();
                    default: return null;
                }
            }
            catch (Exception)
            {
                // Something this code doesn't know (or an unexpected shape): keep the XML.
                return null;
            }
        }

        // ------------------------------------------------------------------ shared

        static readonly Regex Identifier = new Regex("^[A-Za-z_][A-Za-z0-9_]*$");

        // Global names are always in quotes; other names only when they need them.
        internal static string Name(string name, bool quote)
        {
            return quote || !Identifier.IsMatch(name) ? "\"" + name + "\"" : name;
        }

        internal static IEnumerable<XElement> Kids(XElement e, string name)
        {
            return e.Elements().Where(x => x.Name.LocalName == name);
        }

        internal static XElement Kid(XElement e, string name)
        {
            return Kids(e, name).FirstOrDefault();
        }

        internal static string Attr(XElement e, string name)
        {
            return (string)e.Attribute(name) ?? "";
        }

        // Absolute address, as TIA writes it: %DB4330, DBX68.3 (after %DBn.), %I0.0, %MW10, %QD4.
        internal static string AddressText(XElement a)
        {
            string area = Attr(a, "Area"), type = Attr(a, "Type"), block = Attr(a, "BlockNumber");
            if (block.Length > 0) return "%" + area + block;

            int offset;
            if (!int.TryParse(Attr(a, "BitOffset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out offset))
                throw new NotSupportedException("Address without BitOffset");
            bool bit = type == "Bool";
            string place = bit ? (offset / 8) + "." + (offset % 8) : (offset / 8).ToString(CultureInfo.InvariantCulture);
            string size = bit ? "X" : SizeLetter(type);
            switch (area)
            {
                case "DB": return "DB" + size + place;
                case "Input": return "%I" + (bit ? "" : size) + place;
                case "Output": return "%Q" + (bit ? "" : size) + place;
                case "Memory": return "%M" + (bit ? "" : size) + place;
                default: throw new NotSupportedException("Address area " + area);
            }
        }

        static string SizeLetter(string type)
        {
            switch (type)
            {
                case "Byte": case "SInt": case "USInt": case "Char": return "B";
                case "Word": case "Int": case "UInt": case "WChar": case "Date": case "S5Time": return "W";
                case "DWord": case "DInt": case "UDInt": case "Real": case "Time": case "Time_Of_Day": return "D";
                default: throw new NotSupportedException("Address type " + type);
            }
        }

        // ------------------------------------------------------------------ SCL networks

        static class Scl
        {
            public static List<string> Lines(XElement st)
            {
                var sb = new StringBuilder();
                foreach (XElement e in st.Elements()) Write(e, sb);
                var lines = sb.ToString().Split('\n').Select(l => l.TrimEnd()).ToList();
                while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
                while (lines.Count > 0 && lines[lines.Count - 1].Length == 0) lines.RemoveAt(lines.Count - 1);
                return lines;
            }

            static int Num(XElement e)
            {
                int n;
                return int.TryParse(Attr(e, "Num"), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) ? n : 1;
            }

            static void Write(XElement e, StringBuilder sb)
            {
                switch (e.Name.LocalName)
                {
                    case "Token": sb.Append(Attr(e, "Text")); break;
                    case "Blank": sb.Append(' ', Num(e)); break;
                    case "NewLine": sb.Append('\n', Num(e)); break;
                    case "Text": sb.Append(e.Value); break;
                    case "LineComment":
                        sb.Append("//");
                        foreach (XElement c in e.Elements()) Write(c, sb);
                        break;
                    case "Comment":
                        sb.Append("(*");
                        foreach (XElement c in e.Elements()) Write(c, sb);
                        sb.Append("*)");
                        break;
                    case "Access": Access(e, sb); break;
                    case "Parameter":
                        sb.Append(Attr(e, "Name"));
                        foreach (XElement c in e.Elements()) Write(c, sb);
                        break;
                    case "NamelessParameter":
                        foreach (XElement c in e.Elements()) Write(c, sb);
                        break;
                    case "Address": sb.Append(AddressText(e)); break;
                    case "TemplateValue": case "BooleanAttribute": break; // type details, not part of the text
                    default: throw new NotSupportedException(e.Name.LocalName);
                }
            }

            static void Access(XElement e, StringBuilder sb)
            {
                string scope = Attr(e, "Scope");
                XElement constant = Kid(e, "Constant");
                switch (scope)
                {
                    case "LocalVariable":
                        sb.Append('#');
                        Symbol(Kid(e, "Symbol"), sb, false);
                        break;
                    case "GlobalVariable":
                        Symbol(Kid(e, "Symbol"), sb, true);
                        break;
                    case "LiteralConstant":
                    case "TypedConstant":
                        sb.Append(Kid(constant, "ConstantValue").Value);
                        break;
                    case "LocalConstant":
                        sb.Append('#').Append(Name(Attr(constant, "Name"), false));
                        break;
                    case "GlobalConstant":
                        sb.Append(Name(Attr(constant, "Name"), true));
                        break;
                    case "Call":
                        foreach (XElement c in e.Elements()) Call(c, sb);
                        break;
                    case "PredefinedVariable": // e.g. ENO
                        XElement predefined = Kid(e, "PredefinedVariable");
                        if (predefined != null) sb.Append(Attr(predefined, "Name"));
                        else Symbol(Kid(e, "Symbol"), sb, false);
                        break;
                    case "Address": // %DB4330.DBX68.3: Address elements and "." tokens inside a Symbol
                        Symbol(Kid(e, "Symbol"), sb, false);
                        break;
                    default: throw new NotSupportedException("Access " + scope);
                }
            }

            static void Symbol(XElement symbol, StringBuilder sb, bool global)
            {
                if (symbol == null) throw new NotSupportedException("Access without Symbol");
                bool first = true;
                foreach (XElement c in symbol.Elements())
                {
                    if (c.Name.LocalName == "Component")
                    {
                        bool hasQuotes = Kids(c, "BooleanAttribute").Any(b => Attr(b, "Name") == "HasQuotes" && b.Value == "true");
                        sb.Append(Name(Attr(c, "Name"), (global && first) || hasQuotes));
                        foreach (XElement inner in c.Elements()) Write(inner, sb); // array index: [ ... ]
                        first = false;
                    }
                    else Write(c, sb);
                }
            }

            static void Call(XElement call, StringBuilder sb)
            {
                switch (call.Name.LocalName)
                {
                    case "Instruction":
                        sb.Append(Attr(call, "Name"));
                        foreach (XElement c in call.Elements()) Write(c, sb);
                        break;
                    case "CallInfo":
                        XElement instance = Kid(call, "Instance");
                        sb.Append(instance != null ? Fbd.InstanceText(instance) : Name(Attr(call, "Name"), true));
                        foreach (XElement c in call.Elements())
                            if (c.Name.LocalName != "Instance") Write(c, sb);
                        break;
                    default: throw new NotSupportedException("Call " + call.Name.LocalName);
                }
            }
        }

        // ------------------------------------------------------------------ FBD networks

        sealed class Fbd
        {
            // One end of a wire.
            sealed class Con
            {
                public string Kind;   // IdentCon (operand), NameCon (box pin), OpenCon, Powerrail
                public string UId;
                public string Pin;
            }

            readonly Dictionary<string, XElement> parts = new Dictionary<string, XElement>();   // Part or Call, by UId
            readonly List<string> order = new List<string>();                                   // parts in document order
            readonly Dictionary<string, string> operands = new Dictionary<string, string>();    // Access text, by UId
            readonly Dictionary<string, Con> drivers = new Dictionary<string, Con>();           // "uid|pin" -> what drives it
            readonly Dictionary<string, List<Con>> sinks = new Dictionary<string, List<Con>>(); // "uid|pin" -> where an output goes
            readonly Dictionary<string, List<string>> pins = new Dictionary<string, List<string>>(); // pins of a part, in wire order
            readonly Dictionary<string, string> labels = new Dictionary<string, string>();      // boxes whose ENO is used: B1, B2...

            public Fbd(XElement flgNet)
            {
                XElement partsElement = Kid(flgNet, "Parts"), wiresElement = Kid(flgNet, "Wires");
                if (partsElement == null) throw new NotSupportedException("FlgNet without Parts");
                if (flgNet.Descendants().Any(d => d.Name.LocalName == "Powerrail") ||
                    partsElement.Elements().Any(p => p.Name.LocalName == "Part" && Attr(p, "Name") == "Contact"))
                    throw new NotSupportedException("LAD network");

                foreach (XElement p in partsElement.Elements())
                {
                    string uid = Attr(p, "UId");
                    switch (p.Name.LocalName)
                    {
                        case "Access": operands[uid] = AccessText(p); break;
                        case "Part": case "Call": parts[uid] = p; order.Add(uid); break;
                        default: throw new NotSupportedException("Parts " + p.Name.LocalName);
                    }
                }

                foreach (XElement w in wiresElement == null ? Enumerable.Empty<XElement>() : wiresElement.Elements())
                {
                    List<Con> ends = w.Elements().Select(ToCon).ToList();
                    if (ends.Count < 2) continue;
                    Con source = ends[0];
                    if (source.Kind == "NameCon") Remember(source);
                    foreach (Con target in ends.Skip(1))
                    {
                        if (target.Kind == "NameCon")
                        {
                            drivers[target.UId + "|" + target.Pin] = source;
                            Remember(target);
                        }
                        if (source.Kind == "NameCon")
                        {
                            List<Con> list;
                            if (!sinks.TryGetValue(source.UId + "|" + source.Pin, out list))
                                sinks[source.UId + "|" + source.Pin] = list = new List<Con>();
                            list.Add(target);
                        }
                    }
                }

                // Boxes whose ENO drives something get a label, in part order.
                var enoUsed = new HashSet<string>(drivers.Values.Where(c => c.Kind == "NameCon" && c.Pin == "eno").Select(c => c.UId));
                foreach (string uid in order.Where(enoUsed.Contains))
                    labels[uid] = "B" + (labels.Count + 1).ToString(CultureInfo.InvariantCulture);
            }

            static Con ToCon(XElement e)
            {
                string kind = e.Name.LocalName;
                if (kind != "IdentCon" && kind != "NameCon" && kind != "OpenCon" && kind != "Powerrail")
                    throw new NotSupportedException("Wire " + kind);
                return new Con { Kind = kind, UId = Attr(e, "UId"), Pin = Attr(e, "Name") };
            }

            void Remember(Con c)
            {
                List<string> list;
                if (!pins.TryGetValue(c.UId, out list)) pins[c.UId] = list = new List<string>();
                if (!list.Contains(c.Pin)) list.Add(c.Pin);
            }

            // ---------------------------------------------------------- operands

            internal static string AccessText(XElement access)
            {
                string scope = Attr(access, "Scope");
                XElement constant = Kid(access, "Constant");
                switch (scope)
                {
                    case "LocalVariable": return "#" + SymbolText(Kid(access, "Symbol"), false);
                    case "GlobalVariable": return SymbolText(Kid(access, "Symbol"), true);
                    case "LiteralConstant":
                    case "TypedConstant": return Kid(constant, "ConstantValue").Value;
                    case "LocalConstant": return "#" + Name(Attr(constant, "Name"), false);
                    case "GlobalConstant": return Name(Attr(constant, "Name"), true);
                    case "Address":
                        XElement symbol = Kid(access, "Symbol");
                        IEnumerable<XElement> addresses = symbol != null ? Kids(symbol, "Address") : Kids(access, "Address");
                        string text = string.Join(".", addresses.Select(AddressText));
                        if (text.Length == 0) throw new NotSupportedException("Address access without Address");
                        return text;
                    default: throw new NotSupportedException("Access " + scope);
                }
            }

            static string SymbolText(XElement symbol, bool global)
            {
                if (symbol == null) throw new NotSupportedException("Access without Symbol");
                return string.Join(".", Kids(symbol, "Component").Select((c, i) => ComponentText(c, global && i == 0)));
            }

            static string ComponentText(XElement c, bool quote)
            {
                string text = Name(Attr(c, "Name"), quote);
                List<XElement> index = Kids(c, "Access").ToList();
                if (index.Count > 0) text += "[" + string.Join(", ", index.Select(AccessText)) + "]";
                string slice = Attr(c, "SliceAccessModifier"); // e.g. x9 -> .%X9
                if (slice.Length > 0) text += ".%" + char.ToUpperInvariant(slice[0]) + slice.Substring(1);
                return text;
            }

            // Instance of a timer, FB call etc.: "DB".a.b (global) or #a.b (multi-instance).
            internal static string InstanceText(XElement instance)
            {
                bool global = Attr(instance, "Scope") == "GlobalVariable";
                string text = string.Join(".", Kids(instance, "Component").Select((c, i) => ComponentText(c, global && i == 0)));
                return global ? text : "#" + text;
            }

            // ---------------------------------------------------------- expressions

            Con Driver(string uid, string pin)
            {
                Con c;
                return drivers.TryGetValue(uid + "|" + pin, out c) ? c : null;
            }

            bool Negated(string uid, string pin)
            {
                return Kids(parts[uid], "Negated").Any(n => Attr(n, "Name") == pin);
            }

            static bool Connected(Con c)
            {
                return c != null && c.Kind != "OpenCon";
            }

            List<string> PinsOf(string uid)
            {
                List<string> list;
                return pins.TryGetValue(uid, out list) ? list : new List<string>();
            }

            // "in1", "in2", ... in numeric order.
            List<string> NumberedInputs(string uid, string prefix)
            {
                return PinsOf(uid).Where(p => Regex.IsMatch(p, "^" + prefix + "[0-9]+$") && Driver(uid, p) != null)
                                  .OrderBy(p => int.Parse(p.Substring(prefix.Length), CultureInfo.InvariantCulture))
                                  .ToList();
            }

            string Expr(Con c, bool nested)
            {
                if (c == null || c.Kind == "OpenCon") return "<not connected>";
                if (c.Kind == "Powerrail") return "TRUE";
                if (c.Kind == "IdentCon")
                {
                    string text;
                    if (!operands.TryGetValue(c.UId, out text)) throw new NotSupportedException("Unknown operand");
                    return text;
                }
                return Output(c.UId, c.Pin, nested);
            }

            string Input(string uid, string pin, bool nested)
            {
                string e = Expr(Driver(uid, pin), Negated(uid, pin) || nested);
                return Negated(uid, pin) ? "NOT " + e : e;
            }

            static string Wrap(string e, bool nested)
            {
                return nested ? "(" + e + ")" : e;
            }

            static readonly Dictionary<string, string> Logic = new Dictionary<string, string> { { "A", "AND" }, { "O", "OR" }, { "X", "XOR" } };
            static readonly Dictionary<string, string> Compare = new Dictionary<string, string>
                { { "Eq", "=" }, { "Ne", "<>" }, { "Gt", ">" }, { "Lt", "<" }, { "Ge", ">=" }, { "Le", "<=" } };
            static readonly Dictionary<string, string> Math = new Dictionary<string, string>
                { { "Add", "+" }, { "Sub", "-" }, { "Mul", "*" }, { "Div", "/" }, { "Mod", "MOD" }, { "And", "AND" }, { "Or", "OR" }, { "Xor", "XOR" } };

            // The value at an output pin of a part.
            string Output(string uid, string pin, bool nested)
            {
                XElement part;
                if (!parts.TryGetValue(uid, out part)) throw new NotSupportedException("Unknown part");
                string name = part.Name.LocalName == "Call" ? "Call" : Attr(part, "Name");

                if (Negated(uid, pin) && pin != "in") // a negated output, e.g. an AND with NOT at its output
                    return "NOT " + Wrap(OutputValue(uid, name, pin, false), true);
                return OutputValue(uid, name, pin, nested);
            }

            string OutputValue(string uid, string name, string pin, bool nested)
            {
                if (pin == "eno") return "ENO(" + Label(uid) + ")";

                string op;
                if (Logic.TryGetValue(name, out op))
                {
                    List<string> inputs = NumberedInputs(uid, "in");
                    if (inputs.Count == 1) return Input(uid, inputs[0], nested);
                    return Wrap(string.Join(" " + op + " ", inputs.Select(p => Input(uid, p, true))), nested);
                }
                if (Compare.TryGetValue(name, out op))
                    return Wrap(Input(uid, "in1", true) + " " + op + " " + Input(uid, "in2", true), nested);
                if (Math.TryGetValue(name, out op))
                    return Wrap(string.Join(" " + op + " ", NumberedInputs(uid, "in").Select(p => Input(uid, p, true))), nested);

                switch (name)
                {
                    case "Coil": case "SCoil": case "RCoil": return Input(uid, "in", nested); // passes its input on
                    case "Sr": case "Rs": return Input(uid, "operand", nested);                // the flip-flop's bit
                    case "PBox": return "P_EDGE(" + Input(uid, "in", false) + ", " + Input(uid, "bit", false) + ")";
                    case "NBox": return "N_EDGE(" + Input(uid, "in", false) + ", " + Input(uid, "bit", false) + ")";
                    case "Move": return Input(uid, "in", nested);
                    case "Inv": return "NOT " + Input(uid, "in", true);
                    case "Neg": return "-" + Input(uid, "in", true);
                    case "Abs": return "ABS(" + Input(uid, "in", false) + ")";
                    case "InRange": return "IN_RANGE(MIN := " + Input(uid, "min", false) + ", VAL := " + Input(uid, "in", false) + ", MAX := " + Input(uid, "max", false) + ")";
                    case "OutRange": return "OUT_RANGE(MIN := " + Input(uid, "min", false) + ", VAL := " + Input(uid, "in", false) + ", MAX := " + Input(uid, "max", false) + ")";
                }

                // Instructions with an instance (timers, PID...), block calls and other boxes:
                // their outputs are read as <instance or box>.<pin>.
                return Target(uid) + "." + pin;
            }

            string Label(string uid)
            {
                string label;
                return labels.TryGetValue(uid, out label) ? label : "?";
            }

            // What a box is called in a statement: its instance, the called block, or the instruction name.
            string Target(string uid)
            {
                XElement part = parts[uid];
                if (part.Name.LocalName == "Call")
                {
                    XElement info = Kid(part, "CallInfo");
                    XElement instance = info == null ? null : Kid(info, "Instance");
                    return instance != null ? InstanceText(instance) : Name(info == null ? "?" : Attr(info, "Name"), true);
                }
                XElement inst = Kid(part, "Instance");
                return inst != null ? InstanceText(inst) : Attr(part, "Name").ToUpperInvariant();
            }

            // ---------------------------------------------------------- statements

            public List<string> Lines()
            {
                var lines = new List<string>();
                foreach (string uid in order)
                {
                    string statement = Statement(uid);
                    if (statement == null) continue;
                    string label;
                    if (labels.TryGetValue(uid, out label)) statement = "[" + label + "] " + statement;
                    lines.AddRange(statement.Split('\n'));
                }
                return lines;
            }

            // Operands that an output pin writes to directly.
            List<string> WrittenOperands(string uid, string pin)
            {
                List<Con> list;
                return sinks.TryGetValue(uid + "|" + pin, out list)
                    ? list.Where(c => c.Kind == "IdentCon").Select(c => Expr(c, false)).ToList()
                    : new List<string>();
            }

            string Statement(string uid)
            {
                XElement part = parts[uid];
                string name = part.Name.LocalName == "Call" ? "Call" : Attr(part, "Name");

                switch (name)
                {
                    case "Coil":
                        return Input(uid, "operand", false) + " := " + Input(uid, "in", false) + ";";
                    case "SCoil":
                        return "IF " + Input(uid, "in", false) + " THEN " + Input(uid, "operand", false) + " := TRUE; END_IF;";
                    case "RCoil":
                        return "IF " + Input(uid, "in", false) + " THEN " + Input(uid, "operand", false) + " := FALSE; END_IF;";
                    case "Sr":
                        return Input(uid, "operand", false) + " := SR(S := " + Input(uid, "s", false) + ", R1 := " + Input(uid, "r1", false) + ");";
                    case "Rs":
                        return Input(uid, "operand", false) + " := RS(R := " + Input(uid, "r", false) + ", S1 := " + Input(uid, "s1", false) + ");";
                }

                // Pure logic (AND, OR, compare, edge...) is part of the expressions that use it;
                // it is only a statement of its own if its output is written to an operand.
                bool pure = Logic.ContainsKey(name) || Compare.ContainsKey(name) ||
                            name == "PBox" || name == "NBox" || name == "InRange" || name == "OutRange";
                var body = new List<string>();
                if (pure)
                {
                    foreach (string target in WrittenOperands(uid, "out"))
                        body.Add(target + " := " + Output(uid, "out", false) + ";");
                    return body.Count == 0 ? null : string.Join(" ", body);
                }

                if (name == "Move")
                {
                    foreach (string pin in PinsOf(uid).Where(p => p.StartsWith("out", StringComparison.Ordinal)))
                        foreach (string target in WrittenOperands(uid, pin))
                            body.Add(target + " := " + Input(uid, "in", false) + ";");
                }
                else if (Math.ContainsKey(name) || name == "Inv" || name == "Neg" || name == "Abs")
                {
                    foreach (string target in WrittenOperands(uid, "out"))
                        body.Add(target + " := " + OutputValue(uid, name, "out", false) + ";");
                }
                else if (name == "Inc" || name == "Dec")
                {
                    string operand = Input(uid, "operand", false);
                    body.Add(operand + " := " + operand + (name == "Inc" ? " + 1;" : " - 1;"));
                }
                else
                {
                    body.Add(CallText(uid) + ";");
                }
                if (body.Count == 0) body.Add("(" + name + " without connected outputs);");

                string statement = string.Join(" ", body);
                Con en = Driver(uid, "en");
                if (!Connected(en) || en.Kind == "Powerrail") return statement;
                string condition = Input(uid, "en", false);
                return statement.Contains("\n")
                    ? "IF " + condition + " THEN\n    " + statement.Replace("\n", "\n    ") + "\nEND_IF;"
                    : "IF " + condition + " THEN " + statement + " END_IF;";
            }

            // A box as a call: inputs as "Pin := value", outputs written to operands as "Pin => operand".
            // A long call gets one parameter per line, as TIA writes it, so a changed parameter
            // shows up as one changed line.
            string CallText(string uid)
            {
                var args = new List<string>();
                foreach (string pin in PinsOf(uid))
                {
                    if (pin == "en" || pin == "eno") continue;
                    Con driver = Driver(uid, pin);
                    if (driver != null)
                    {
                        if (Connected(driver)) args.Add(pin + " := " + Input(uid, pin, false));
                        continue;
                    }
                    foreach (string target in WrittenOperands(uid, pin))
                        args.Add(pin + " => " + target);
                }
                string callee = Target(uid);
                string oneLine = callee + "(" + string.Join(", ", args) + ")";
                if (args.Count < 2 || oneLine.Length <= 100) return oneLine;
                return callee + "(" + string.Join(",\n" + new string(' ', callee.Length + 1), args) + ")";
            }
        }
    }
}
