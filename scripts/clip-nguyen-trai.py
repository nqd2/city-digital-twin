"""Create the fixed 200 m Brain demo input from the cached 400 m OSM extract.

Run from the repo root with Python 3.10+. Uses the same local scaled Mercator
projection as CoordinateTransform.cs. Do not upload this derived file to OSM:
the boundary nodes are local only. Buildings are retained whole at the edge.
"""
from math import atan, cos, degrees, exp, log, pi, radians, sqrt, tan
from pathlib import Path
import xml.etree.ElementTree as ET

LAT, LON, R = 20.995620, 105.809100, 200
SCALE = 6378137 * cos(radians(LAT))
Y0 = log(tan(pi/4 + radians(LAT)/2))
SOURCE = '8dd862b4ff0b31365d64609d519444783b07e20e8fe6628fd8858ee5c92819a6.osm'


def project(node):
    return (SCALE * radians(float(node.get('lon')) - LON),
            SCALE * (log(tan(pi/4 + radians(float(node.get('lat'))/2))) - Y0))


def inverse(x, y):
    return dict(lat=f'{degrees(2*atan(exp(Y0 + y/SCALE)) - pi/2):.10f}',
                lon=f'{LON + degrees(x/SCALE):.10f}')


def clip(ids, points, nodes):
    """Intersect each edge with the disk, keeping disjoint runs disconnected."""
    runs = []
    for a, b in zip(ids, ids[1:]):
        x, y = points[a]
        dx, dy = points[b][0]-x, points[b][1]-y
        aa, bb, cc = dx*dx+dy*dy, x*dx+y*dy, x*x+y*y-R*R
        disc = bb*bb-aa*cc
        if aa == 0 or disc <= 0:
            continue
        lo, hi = max(0, (-bb-sqrt(disc))/aa), min(1, (-bb+sqrt(disc))/aa)
        if lo >= hi:
            continue
        edge = []
        for t in (lo, hi):
            if t == 0 or t == 1:
                edge.append(a if t == 0 else b)
            else:
                key = str(90_000_000_000 + len(nodes))
                nodes[key] = ET.Element('node', id=key, **inverse(x+dx*t, y+dy*t))
                edge.append(key)
        if runs and runs[-1][-1] == edge[0]:
            runs[-1].append(edge[1])
        else:
            runs.append(edge)
    return runs


def main():
    src = ET.parse(Path('UnityProject/Assets/Project/Cache/OSM')/SOURCE).getroot()
    root = ET.Element('osm', version='0.6', generator='Nguyen Trai 200m clip',
                      copyright='OpenStreetMap contributors', license='https://opendatacommons.org/licenses/odbl/1-0/')
    ET.SubElement(root, 'bounds', **{'min'+k:v for k,v in inverse(-R,-R).items()},
                  **{'max'+k:v for k,v in inverse(R,R).items()})
    nodes = {n.get('id'): n for n in src.findall('node')}
    points = {i:project(n) for i,n in nodes.items()}
    ways, used = {}, set()
    for w in src.findall('way'):
        ids = [ref.get('ref') for ref in w.findall('nd')]
        if len(ids)<2 or not all(i in nodes for i in ids):
            continue
        tags = {t.get('k'):t.get('v') for t in w.findall('tag')}
        if 'highway' in tags:
            runs = clip(ids, points, nodes)
        elif any(k in tags for k in ('building','landuse','natural','leisure','waterway','amenity')) and any(sum(z*z for z in points[i]) <= R*R for i in ids):
            runs = [ids]
        else:
            continue
        for j, run in enumerate(runs):
            key = w.get('id') if not j else str(80_000_000_000 + len(ways))
            way = ways[key] = ET.Element('way',id=key)
            for node_id in run:
                ET.SubElement(way,'nd',ref=node_id)
            way.extend(w.findall('tag'))
            used.update(run)
    # The SW approach is split by OSM 2 m from the rim. Join this stub to
    # its sole, identical continuation so the entry lane can fit a vehicle.
    stub, approach = ways['264434802'], ways['948123045']
    shared = stub.findall('nd')[-1].get('ref')
    assert approach.find('nd').get('ref') == shared
    assert sum(nd.get('ref') == shared for w in ways.values() for nd in w.findall('nd')) == 2
    for k in ('highway','name','oneway','lanes','maxspeed'):
        assert stub.find(f"tag[@k='{k}']").get('v') == approach.find(f"tag[@k='{k}']").get('v')
    approach.insert(0, stub.find('nd'))
    del ways['264434802']
    for key, node in nodes.items():
        if key not in used:
            continue
        clean = ET.SubElement(root,'node', **{k:node.get(k) for k in ('id','lat','lon')})
        clean.extend(node.findall('tag'))
    root.extend(ways.values())
    for relation in src.findall('relation'):
        members = relation.findall('member')
        if members and all(m.get('ref') in {'node':used,'way':ways}.get(m.get('type'),()) for m in members):
            clean = ET.SubElement(root,'relation',id=relation.get('id'))
            clean.extend(members + relation.findall('tag'))
    ET.indent(root)
    ET.ElementTree(root).write('TestData/OSM/nguyen_trai_r200.osm', encoding='utf-8', xml_declaration=True)
    print(f'{len(used)} nodes, {len(ways)} ways, centre {LAT}, {LON}, radius {R}m')


if __name__ == '__main__':
    main()
