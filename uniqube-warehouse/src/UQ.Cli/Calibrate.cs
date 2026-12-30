using System.Text.Json;
using UQ.Core.Analysis;
using UQ.Core.Model;

namespace UQ.Cli;

/// <summary>Compares the design engine with the design tool's files of the developer pack (uq calibrate &lt;design_files folder&gt;).</summary>
public static class Calibrate
{
    public static int Run(string folder, TextWriter o)
    {
        foreach (var path in Directory.GetFiles(folder, "fd_*.json").OrderBy(p => p))
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var r = doc.RootElement;
            o.WriteLine($"===== {Path.GetFileName(path)}");
            if (Environment.GetEnvironmentVariable("UQ_CAL_SECTIONS") == "1") Sections(r, o);
            Reactions(r, Path.GetFileNameWithoutExtension(path)[3..], o);
        }
        return 0;
    }

    static double Knee(JsonElement r)
    {
        if (r.TryGetProperty("geo", out var g) && g.TryGetProperty("K", out var k) && k.ValueKind == JsonValueKind.Number) return k.GetDouble();
        return r.GetProperty("inp").GetProperty("kneeCol").GetDouble();
    }

    static void Reactions(JsonElement r, string job, TextWriter o)
    {
        var inp = DesignInput.FromDesignFile(r, job, true);
        var geo = Geometry.Of(inp, Knee(r));
        var sel = r.GetProperty("sel").EnumerateObject().ToDictionary(p => p.Name, p => Sec(p.Value));
        var sd = new SecondaryDesign(inp, geo, sel);
        var refSec = r.GetProperty("secondary");
        foreach (var c in sd.Checks)
        {
            JsonElement v;
            if (refSec.TryGetProperty(c.Key, out v)) { }
            else if (r.GetProperty("gable").TryGetProperty(c.Key, out v)) { if (c.Key == "corner") v = v.GetProperty("col"); }
            else continue;
            double rp = v.TryGetProperty("P", out var pp) ? pp.GetDouble() : 0;
            o.WriteLine($"  sec {c.Key,-9} u {P(c.U, v.GetProperty("u").GetDouble())} M {P(c.M, v.GetProperty("M").GetDouble())} P {P(c.P, rp)}" +
                        (v.TryGetProperty("phiMn", out var pm) ? $" φMn {P(c.PhiMn, pm.GetDouble())}" : "") +
                        (v.TryGetProperty("phiPn", out var pn) ? $" φPn {P(c.PhiPn, pn.GetDouble())}" : "") +
                        (v.TryGetProperty("defl", out var df) ? $" defl {P(c.Defl, df.GetDouble())}" : "") + $"  {c.Combo} / {v.GetProperty("name").GetString()}");
        }
        if (Environment.GetEnvironmentVariable("UQ_CAL_P") == "1")
        {
            void Ax(string tag, Section s, double lx, double ly, double lt)
            {
                var a = SectionStrength.Of(s, inp.Fy).Compression(lx, ly, lt);
                o.WriteLine($"    {tag} {s.Id} L {lx:F2}/{ly:F2}/{lt:F2}: φPne {0.85 * a.Pne:F1} φPnl {0.85 * a.Pnl:F1} φPnd {0.85 * a.Pnd:F1}");
            }
            Ax("purlinE", sel["purlinE"], geo.Bay, geo.Bay, geo.Bay);
            var gr = sd.Checks.First(c => c.Key == "gableRaf");
            double gl = geo.Psp / Math.Cos(geo.Theta);
            Ax("gableRaf", gr.Section, gl, gl, gl);
            Ax("gableRaf", gr.Section, gl, geo.PSp, geo.PSp);
            Ax("gableRaf", gr.Section, gl, 0.001, 0.001);
        }
        var br = r.GetProperty("gable").GetProperty("bracing");
        o.WriteLine($"  rods roof F {P(sd.RoofRodForce, br.GetProperty("roof").GetProperty("F").GetDouble())} wall F {P(sd.WallRodForce, br.GetProperty("wall").GetProperty("F").GetDouble())} cap {P(SecondaryDesign.RodCap(sd.RoofRod), br.GetProperty("roof").GetProperty("cap").GetDouble())} d {sd.RoofRod}/{br.GetProperty("roof").GetProperty("d").GetDouble()} {sd.WallRod}/{br.GetProperty("wall").GetProperty("d").GetDouble()}");
        foreach (var fr in new[] { "int", "end" })
        {
            if (!r.GetProperty("frames").TryGetProperty(fr, out var f)) continue;
            var pm = PortalModel.Build(inp, geo, fr, sel);
            o.WriteLine($"  {fr}: LrRed {P(pm.LrRed, f.GetProperty("LrRed").GetDouble())} Wseis {P(pm.Wseis, f.GetProperty("Wseis").GetDouble() / 1000)}");
            if (Environment.GetEnvironmentVariable("UQ_CAL_T") == "1")
            {
                var T = pm.Cases.First(c => c.Name.StartsWith("Temperature"));
                var u = new Frame2D.LoadCase("u"); var gr = new Frame2D.LoadCase("g");
                foreach (var th in T.Thermal) { u.Thermal.Add((th.element, th.strain, 0)); gr.Thermal.Add((th.element, 0, th.curvature)); }
                var kn = new Frame2D.LoadCase("k"); var co = new Frame2D.LoadCase("c"); var cg = new Frame2D.LoadCase("cg");
                foreach (var m in pm.Members)
                    foreach (var (e, _, _) in m.Elements)
                    {
                        if (m.Group == "knee") kn.Thermal.Add((e, Steel.Alpha * inp.DT, 0));
                        if (m.Group.StartsWith("col")) co.Thermal.Add((e, Steel.Alpha * inp.DT, 0));
                        if (m.Group == "colExt") cg.Thermal.Add((e, 0, (m.PlusY == "outer" ? -1 : 1) * Steel.Alpha * inp.DTg / (m.Section.D / 1000.0)));
                    }
                string Hs(Frame2D.LoadCase c) { var rr = pm.Frame.Solve(c); return string.Join(",", pm.Bases.Select(b => $"{rr.Reactions[b].H:0.00000}")); }
                var refT = f.GetProperty("reactions").EnumerateArray().First(x => x.GetProperty("name").GetString()!.StartsWith("Temperature"));
                o.WriteLine($"    T ref {string.Join(",", refT.GetProperty("R").EnumerateArray().Select(x => x.GetProperty("H").GetDouble().ToString("0.00000")))}");
                o.WriteLine($"    T u {Hs(u)} | g {Hs(gr)} | knee {Hs(kn)} | col {Hs(co)} | colgrad {Hs(cg)}");
            }
            var pd = new PortalDesign(pm);
            foreach (var g in f.GetProperty("groups").EnumerateObject())
            {
                var v = g.Value;
                var mine = pd.Groups.FirstOrDefault(x => x.Group == g.Name);
                if (mine is null) { o.WriteLine($"    group {g.Name} (missing)"); continue; }
                o.WriteLine($"    group {g.Name,-6} u {P(mine.U, v.GetProperty("u").GetDouble())} uPM {P(mine.UPM, v.GetProperty("uPM").GetDouble())} uMV {P(mine.UMV, v.GetProperty("uMV").GetDouble())}" +
                            $" s {mine.S:0.000}/{v.GetProperty("s").GetDouble():0.000} Lb {mine.Lb:0.000}/{v.GetProperty("Lb").GetDouble():0.000} Cb {mine.Cb:0.000}/{v.GetProperty("Cb").GetDouble():0.000}" +
                            $" Mu {P(mine.Mu, v.GetProperty("Mu").GetDouble())} Nu {P(mine.Nu, v.GetProperty("Nu").GetDouble())} Vu {P(mine.Vu, v.GetProperty("Vu").GetDouble())} φMn {P(mine.PhiMn, v.GetProperty("phiMn").GetDouble())}");
                if (mine.Combo != v.GetProperty("combo").GetString()) o.WriteLine($"        combo {mine.Combo}  ref {v.GetProperty("combo").GetString()}");
            }
            var sv = f.GetProperty("service");
            o.WriteLine($"    service vert {P(pd.Service.Vert, sv.GetProperty("vert").GetDouble())} drift {P(pd.Service.Drift, sv.GetProperty("drift").GetDouble())} {pd.Service.DriftCase} / {sv.GetProperty("driftCase").GetString()}");
            var jd = new JointDesign(pd);
            foreach (var b in f.GetProperty("bolts").EnumerateObject())
            {
                if (!jd.Bolts.TryGetValue(b.Name, out var mb)) { o.WriteLine($"    bolts {b.Name} (missing)"); continue; }
                o.WriteLine($"    bolts {b.Name,-10} fmax {P(mb.FMax, b.Value.GetProperty("fmax").GetDouble())} cap {P(mb.Cap, b.Value.GetProperty("cap").GetDouble())} u {P(mb.U, b.Value.GetProperty("u").GetDouble())} M {mb.Force.M:0.00} V {mb.Force.V:0.00} N {mb.Force.N:0.00}");
            }
            if (Environment.GetEnvironmentVariable("UQ_CAL_R") != "1") continue;
            foreach (var rc in f.GetProperty("reactions").EnumerateArray())
            {
                string name = rc.GetProperty("name").GetString()!;
                var lc = pm.Cases.FirstOrDefault(c => c.Name == name);
                if (lc is null) { o.WriteLine($"    {name,-58} (missing)"); continue; }
                var res = pm.Frame.Solve(lc);
                var refs = rc.GetProperty("R").EnumerateArray().ToList();
                var parts = new List<string>();
                for (int k = 0; k < refs.Count && k < pm.Bases.Count; k++)
                {
                    var (H, V, _) = res.Reactions[pm.Bases[k]];
                    parts.Add($"H {H,7:0.000}/{refs[k].GetProperty("H").GetDouble(),-7:0.000} V {V,7:0.000}/{refs[k].GetProperty("V").GetDouble(),-7:0.000}");
                }
                o.WriteLine($"    {name,-58} {string.Join(" | ", parts)}");
            }
        }
    }

    static Section Sec(JsonElement s)
    {
        string id = s.GetProperty("id").GetString()!;
        Section.TryParseId(id, out bool pair, out string series, out int d, out double t);
        return new Section(id, series, pair, d, t, s.GetProperty("w").GetDouble(), "");
    }

    static string P(double mine, double reference) =>
        $"{mine,8:0.00}/{reference,-8:0.00}{(Math.Abs(reference) > 1e-9 ? $"({(mine / reference - 1) * 100,5:+0.0;-0.0}%)" : "")}";

    static void Sections(JsonElement r, TextWriter o)
    {
        var sel = r.GetProperty("sel");
        foreach (var p in sel.EnumerateObject())
        {
            var s = Sec(p.Value);
            var ss = SectionStrength.Of(s);
            o.WriteLine($"  {p.Name,-11} {s.Id,-10} A {P(ss.A, p.Value.GetProperty("A").GetDouble())} Ix {P(ss.Ix / 1e6, p.Value.GetProperty("Ix").GetDouble() / 1e6)}" +
                        $" Iy {ss.Iy / 1e6:0.000} ry {ss.Ry:0.0} J {ss.J:0} Cw {ss.Cw:0.###e0} x0 {ss.X0:0.0} | channel xc {ss.Channel.Xc:0.0} xo {ss.Channel.Xo:0.0} Iy {ss.Channel.Iy / 1e6:0.000} Cw {ss.Channel.Cw:0.###e0}");
        }
        foreach (var fr in new[] { "int", "end" })
        {
            if (!r.GetProperty("frames").TryGetProperty(fr, out var f)) continue;
            foreach (var g in f.GetProperty("groups").EnumerateObject())
            {
                string key = g.Name == "knee" ? $"{fr}_raf" : $"{fr}_{g.Name}";
                var s = Sec(sel.GetProperty(key));
                var ss = SectionStrength.Of(s);
                var v = g.Value;
                var ax = v.GetProperty("axOpt");
                var c = ss.Compression(ax.GetProperty("Lx").GetDouble(), ax.GetProperty("Ly").GetDouble(), ax.GetProperty("Lt").GetDouble());
                var b = ss.Bending(v.GetProperty("Lb").GetDouble(), v.GetProperty("Cb").GetDouble());
                o.WriteLine($"  {fr} {g.Name,-6} {s.Id,-10} Mne {P(b.Mne, v.GetProperty("Mne").GetDouble())} Mnl {P(b.Mnl, v.GetProperty("Mnl").GetDouble())} " +
                            $"Mnd {P(b.Mnd, v.GetProperty("Mnd").GetDouble())} φPn {P(c.Phi, v.GetProperty("phiPn").GetDouble())} φVn {P(ss.PhiVn, v.GetProperty("phiVn").GetDouble())}" +
                            $"  [Pne {c.Pne:0} Pnl {c.Pnl:0} Pnd {c.Pnd:0} Fcre {c.Fcre:0} Pcrl {ss.Pcrl:0} Pcrd {ss.Pcrd:0}]");
            }
        }
    }
}
