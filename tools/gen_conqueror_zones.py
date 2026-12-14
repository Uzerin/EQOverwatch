"""Builds src/EQOverwatch.Core/Discord/ConquerorZones.cs: every zone each Conqueror boss is listed in, with that achievement's
expansion, from a character's achievement export in the EQ folder (any character; the list is the same).
Run from the repo root before a release: python tools/gen_conqueror_zones.py [C:/EQ-Stack/Name_server-Achievements.txt]"""
import glob, re, sys

path = sys.argv[1] if len(sys.argv) > 1 else sorted(glob.glob("C:/EQ-Stack/*-Achievements.txt"))[0]
src = open("src/EQOverwatch.Core/Discord/ConquerorBosses.cs", encoding="utf-8-sig").read()
found = re.findall(r'\["([^"]+)"\]\s*=\s*(\d+)', src)
bosses = {m.lower(): m for m, _ in found}
built_in = {m: int(x) for m, x in found}
names = re.search(r"ExpansionNames \{ get; \} = new\[\]\s*\{(.*?)\};",
                  open("src/EQOverwatch.Core/Maps/ZoneDirectory.cs", encoding="utf-8-sig").read(), re.S).group(1)
expansions = {n.lower(): i + 1 for i, n in enumerate(re.findall(r'"([^"]+)"', names))}
expansions["norrath"] = 1

parent, mobs, order, top = {}, {}, [], None
for line in open(path, encoding="utf-8", errors="replace"):
    p = line.rstrip("\r\n").split("\t")
    if len(p) == 2:
        m = re.match(r"(?:(?:Lesser|Greater) )?Conqueror of (.+)$", p[1])
        top = m.group(1) if m else None
        if top is not None and top not in mobs:
            mobs[top] = []
            order.append(top)
    elif len(p) == 3 and top is not None:
        child = p[2].strip()
        if child.startswith("Conqueror of "):
            parent.setdefault(child[13:], []).append(top)
        elif child.lower() in bosses:
            mobs[top].append(bosses[child.lower()])

def root(zone):
    """The expansion group above the zone (through any parent), else its topmost group."""
    todo, seen, last = [zone], set(), zone
    while todo:
        z = todo.pop(0)
        if z in seen:
            continue
        seen.add(z)
        if z.lower() in expansions:
            return z
        if z not in parent:
            last = z
        todo.extend(parent.get(z, []))
    return last

# A group the game doesn't file under an expansion ("Conqueror of the Void") takes the expansion most of its bosses have on the
# built-in list, counting only bosses listed in one zone.
zones_of = {}
for zone in order:
    for mob in mobs[zone]:
        zones_of.setdefault(mob, set()).add(zone)
votes = {}
for zone in order:
    for mob in mobs[zone]:
        if len(zones_of[mob]) == 1:
            votes.setdefault(root(zone), []).append(built_in[mob])

def expansion(zone):
    r = root(zone)
    if r.lower() in expansions:
        return expansions[r.lower()]
    v = votes.get(r, [])
    return max(set(v), key=v.count) if v else 0

rows = []
for zone in order:
    for mob in mobs[zone]:
        x = expansion(zone)
        if x == 0:
            sys.exit(f"No expansion for Conqueror of {zone}")
        if (mob, zone, x) not in rows:
            rows.append((mob, zone, x))

missing = set(bosses.values()) - {r[0] for r in rows}
if missing:
    sys.exit(f"Not in any Conqueror zone: {sorted(missing)}")

def cs(s):
    return s.replace("\\", "\\\\").replace('"', '\\"')

rows.sort(key=lambda r: (r[0].lower(), r[2], r[1].lower()))
body = "\n".join(f'        ("{cs(m)}", "{cs(z)}", {x}),' for m, z, x in rows)
open("src/EQOverwatch.Core/Discord/ConquerorZones.cs", "w", encoding="utf-8", newline="\n").write(f'''namespace EQOverwatch.Core.Discord;

/// <summary>
/// Every zone each Conqueror boss is listed in ("Conqueror of &lt;zone&gt;"), with that achievement's expansion. A boss listed in
/// several zones (a god fought at home and again in The Prison of the Forsaken) has a row for each.
/// Generated from the game's achievement list by tools/gen_conqueror_zones.py.
/// </summary>
public static class ConquerorZones
{{
    /// <summary>Boss, zone and expansion (1 = Classic), by boss A to Z, oldest expansion first.</summary>
    public static IReadOnlyList<(string Mob, string Zone, int Expansion)> Rows {{ get; }} = new (string, string, int)[]
    {{
{body}
    }};
}}
''')
print(f"{len(rows)} rows for {len(bosses)} bosses")
