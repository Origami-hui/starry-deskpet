# -*- coding: utf-8 -*-
"""Parse a Unity .controller YAML into a compact, readable structural dump."""
import re, sys, io, json

def parse(path):
    raw = io.open(path, encoding='utf-8-sig').read()
    # split into --- !u!CLASS &FILEID blocks
    blocks = []
    cur = None
    for line in raw.splitlines():
        m = re.match(r'^--- !u!(\d+) &(-?\d+)', line)
        if m:
            cur = {'cls': m.group(1), 'fid': m.group(2), 'lines': []}
            blocks.append(cur)
        elif cur is not None:
            cur['lines'].append(line)
    objs = {}
    for b in blocks:
        objs[b['fid']] = b
    return objs

def field(lines, name):
    """Get a top-level (2-space) scalar field value."""
    for ln in lines:
        m = re.match(r'^  ' + re.escape(name) + r': (.*)$', ln)
        if m: return m.group(1).strip()
    return None

def fid_of(s):
    if not s: return None
    m = re.search(r'fileID: (-?\d+)', s)
    return m.group(1) if m else None

def guid_of(s):
    if not s: return None
    m = re.search(r'guid: ([0-9a-f]+)', s)
    return m.group(1) if m else None

def parse_conditions(lines):
    """Parse m_Conditions: list entries with m_ConditionMode / Event / Treshold."""
    conds = []
    i = 0
    while i < len(lines):
        if re.match(r'^  m_Conditions:', lines[i]):
            i += 1
            break
        i += 1
    cur = None
    while i < len(lines):
        ln = lines[i]
        if re.match(r'^  \S', ln) and not ln.strip().startswith('-'):  # next top-level field
            break
        m = re.match(r'^  - m_ConditionMode: (\d+)', ln)
        if m:
            if cur: conds.append(cur)
            cur = {'mode': int(m.group(1))}
        elif cur is not None:
            m2 = re.match(r'^    m_ConditionEvent: (.*)', ln)
            if m2: cur['event'] = m2.group(1).strip()
            m3 = re.match(r'^    m_EventTreshold: (.*)', ln)
            if m3: cur['threshold'] = m3.group(1).strip()
        i += 1
    if cur: conds.append(cur)
    return conds

MODE = {1:'If', 2:'IfNot', 3:'Greater', 4:'Less', 5:'Equals', 6:'NotEqual'}
TYPE = {0:'Float',1:'Float',2:'Int',3:'Int',4:'Bool',5:'Trigger',6:'Trigger'}

def state_label(d, fid):
    if fid in d['states']: return d['states'][fid]['name']
    return '?' + str(fid)

def motion_label(d, st):
    g = st.get('motion_guid')
    if g:
        return d['guid2clip'].get(g, 'clip:' + g)
    mf = st.get('motion_fid')
    if mf in d['blends']: return 'BLEND(' + d['blends'][mf]['name'] + ')'
    if mf in d['states']: return 'state:' + d['states'][mf]['name']
    return '-'

def main(path, guidmap_path=None):
    objs = parse(path)
    # guid -> clip name
    guid2clip = {}
    if guidmap_path:
        for line in io.open(guidmap_path, encoding='utf-8').read().splitlines():
            if '\t' in line:
                g, n = line.split('\t', 1)
                guid2clip[g.strip()] = n.strip()

    # controllers
    ctrls = [o for o in objs.values() if o['cls'] == '91']
    ctrl = ctrls[0]
    params = []
    i = 0
    while i < len(ctrl['lines']):
        if re.match(r'^  m_AnimatorParameters:', ctrl['lines'][i]):
            i += 1; break
        i += 1
    while i < len(ctrl['lines']):
        ln = ctrl['lines'][i]
        if re.match(r'^  \S', ln) and not ln.strip().startswith('-'): break
        m = re.match(r'^  - m_Name: (.*)', ln)
        if m:
            name = m.group(1).strip()
            typ = None
            if i+1 < len(ctrl['lines']):
                mt = re.match(r'^    m_Type: (\d+)', ctrl['lines'][i+1])
                if mt: typ = TYPE.get(int(mt.group(1)), '?')
            params.append({'name': name, 'type': typ})
        i += 1

    layers = []
    i = 0
    while i < len(ctrl['lines']):
        if re.match(r'^  m_AnimatorLayers:', ctrl['lines'][i]):
            i += 1; break
        i += 1
    cur = None
    while i < len(ctrl['lines']):
        ln = ctrl['lines'][i]
        if re.match(r'^  \S', ln) and not ln.strip().startswith('-'): break
        m = re.match(r'^  - serializedVersion:', ln)
        if m:
            if cur: layers.append(cur)
            cur = {}
        elif cur is not None:
            for key, pat in [('name', r'^    m_Name: (.*)'),
                             ('sm', r'^    m_StateMachine: (.*)'),
                             ('blend', r'^    m_BlendingMode: (.*)'),
                             ('weight', r'^    m_DefaultWeight: (.*)'),
                             ('ikpass', r'^    m_IKPass: (.*)')]:
                mm = re.match(pat, ln)
                if mm: cur[key] = mm.group(1).strip()
        i += 1
    if cur: layers.append(cur)

    # states
    states = {}
    for o in objs.values():
        if o['cls'] == '1102':
            fid = o['fid']
            motion = field(o['lines'], 'm_Motion')
            states[fid] = {
                'name': field(o['lines'], 'm_Name') or '',
                'motion_fid': fid_of(motion),
                'motion_guid': guid_of(motion),
                'transitions': [],
            }
            # transition refs
            i = 0
            while i < len(o['lines']):
                if re.match(r'^  m_Transitions:', o['lines'][i]):
                    i += 1; break
                i += 1
            while i < len(o['lines']):
                ln = o['lines'][i]
                if re.match(r'^  \S', ln) and not ln.strip().startswith('-'): break
                t = fid_of(ln)
                if t: states[fid]['transitions'].append(t)
                i += 1

    # blend trees
    blends = {}
    for o in objs.values():
        if o['cls'] == '206':
            blends[o['fid']] = {
                'name': field(o['lines'], 'm_Name') or '',
                'param': field(o['lines'], 'm_BlendParameter'),
                'blendtype': field(o['lines'], 'm_BlendType'),
                'children': [],
            }
            i = 0
            while i < len(o['lines']):
                if re.match(r'^  m_Childs:', o['lines'][i]):
                    i += 1; break
                i += 1
            cur = None
            while i < len(o['lines']):
                ln = o['lines'][i]
                if re.match(r'^  \S', ln) and not ln.strip().startswith('-'): break
                mm = re.match(r'^  - serializedVersion:', ln)
                if mm:
                    cur = {}
                    blends[o['fid']]['children'].append(cur)
                elif cur is not None:
                    for key, pat in [('motion', r'^    m_Motion: (.*)'),
                                     ('threshold', r'^    m_Threshold: (.*)')]:
                        mc = re.match(pat, ln)
                        if mc: cur[key] = mc.group(1).strip()
                i += 1
            for c in blends[o['fid']]['children']:
                c['clip'] = guid2clip.get(guid_of(c.get('motion','')), '?')
                c['motion_fid'] = fid_of(c.get('motion',''))

    # transitions
    trans = {}
    for o in objs.values():
        if o['cls'] == '1101':
            trans[o['fid']] = {
                'conditions': parse_conditions(o['lines']),
                'dst_fid': fid_of(field(o['lines'], 'm_DstState')),
                'duration': field(o['lines'], 'm_TransitionDuration'),
                'exit': field(o['lines'], 'm_ExitTime'),
                'hasExit': field(o['lines'], 'm_HasExitTime'),
            }

    # state machines
    sms = {}
    for o in objs.values():
        if o['cls'] == '1107':
            sm = {'name': field(o['lines'], 'm_Name') or '',
                  'states': [], 'default': None, 'any': [], 'child_sms': []}
            i = 0
            while i < len(o['lines']):
                if re.match(r'^  m_ChildStates:', o['lines'][i]):
                    i += 1; break
                i += 1
            while i < len(o['lines']):
                ln = o['lines'][i]
                if re.match(r'^  \S', ln) and not ln.strip().startswith('-'): break
                f = fid_of(ln)
                if f: sm['states'].append(f)
                i += 1
            sm['default'] = fid_of(field(o['lines'], 'm_DefaultState'))
            # any state transitions
            i = 0
            while i < len(o['lines']):
                if re.match(r'^  m_AnyStateTransitions:', o['lines'][i]):
                    i += 1; break
                i += 1
            while i < len(o['lines']):
                ln = o['lines'][i]
                if re.match(r'^  \S', ln) and not ln.strip().startswith('-'): break
                f = fid_of(ln)
                if f: sm['any'].append(f)
                i += 1
            sms[o['fid']] = sm

    out = {'source': path, 'params': params, 'layers': [], 'states': states,
           'trans': trans, 'sms': sms, 'blends': blends,
           'guid2clip': guid2clip}
    for L in layers:
        L['sm_name'] = sms.get(fid_of(L.get('sm','')), {}).get('name','?')
        out['layers'].append(L)
    return out

def dump_text(d):
    print('=== PARAMS ===')
    for p in d['params']:
        print('  %-22s %s' % (p['name'], p['type']))
    print('\n=== LAYERS ===')
    for idx, L in enumerate(d['layers']):
        print('  [%d] %-16s SM=%s weight=%s IK=%s' % (idx, L.get('name'), L.get('sm_name'), L.get('weight'), L.get('ikpass')))
    print('\n=== STATE MACHINES / STATES / TRANSITIONS ===')
    for smfid, sm in d['sms'].items():
        print('\n-- SM: %s (default=%s) --' % (sm['name'], state_label(d, sm['default'])))
        if sm['any']:
            print('   ANY STATE ->')
            for tid in sm['any']:
                t = d['trans'].get(tid, {})
                conds = ', '.join('%s %s %s' % (MODE.get(c['mode'],c['mode']), c.get('event','?'), c.get('threshold','')) for c in t.get('conditions',[]))
                print('       -> %-24s [%s] dur=%s exit=%s/has=%s' % (state_label(d, t.get('dst_fid')), conds, t.get('duration'), t.get('exit'), t.get('hasExit')))
        for sfid in sm['states']:
            st = d['states'].get(sfid, {})
            ml = motion_label(d, st)
            print('   STATE %-26s motion=%s' % (st.get('name','?'), ml))
            for tid in st.get('transitions', []):
                t = d['trans'].get(tid, {})
                conds = ', '.join('%s %s %s' % (MODE.get(c['mode'],c['mode']), c.get('event','?'), c.get('threshold','')) for c in t.get('conditions',[]))
                print('       -> %-24s [%s] dur=%s exit=%s/has=%s' % (state_label(d, t.get('dst_fid')), conds, t.get('duration'), t.get('exit'), t.get('hasExit')))
    print('\n=== BLEND TREES ===')
    for bf, b in d['blends'].items():
        if not b['children']: continue
        print('  BLEND %s param=%s type=%s' % (b['name'], b['param'], b['blendtype']))
        for c in b['children']:
            print('      %-8s -> %s' % (c.get('threshold','?'), c.get('clip','?')))

if __name__ == '__main__':
    path = sys.argv[1]
    guidmap = sys.argv[2] if len(sys.argv) > 2 else None
    d = main(path, guidmap)
    dump_text(d)
    if len(sys.argv) > 3:
        io.open(sys.argv[3], 'w', encoding='utf-8').write(json.dumps(d, ensure_ascii=False, indent=1, default=str))
