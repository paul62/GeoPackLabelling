"""Small scan interpreter for the exact SCL subset used by FB_LABELLER.

Executes the ACTUAL generated FB body, not a second copy of its state machine.
Not a Siemens compiler or CPU simulator. It cannot validate TIA compatibility,
CPU scheduling, memory consistency, I/O electrical behavior or pneumatic safety.
"""
from copy import deepcopy
from pathlib import Path
from types import SimpleNamespace as Record
import re


class Ton:
    def __init__(self):
        self.start = None
        self.Q = False

    def call(self, now, IN, PT):
        if not IN:
            self.start, self.Q = None, False
        else:
            if self.start is None:
                self.start = now
            self.Q = now - self.start >= PT


TOKEN = re.compile(r"WSTRING#'(?:[^']|'')*'|(?:UDINT|USINT|UINT|DINT|INT|DWORD)#(?:16#[0-9A-Fa-f]+|\d+)|"
                   r'"[A-Za-z_]\w*"(?:\.[A-Za-z_]\w*)+|'
                   r"#[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*|[A-Za-z_]\w*|\d+|:=|<>|<=|>=|[();,:=<>+\-]")


class Parser:
    def __init__(self, text):
        self.tokens = TOKEN.findall(re.sub(r'//[^\n]*', '', text))
        self.pos = 0

    def peek(self, offset=0):
        return self.tokens[self.pos + offset] if self.pos + offset < len(self.tokens) else ''

    def pop(self, expected=None):
        value = self.peek()
        if not value or (expected is not None and value != expected):
            raise ValueError((expected, value, self.tokens[max(0, self.pos-8):self.pos+8]))
        self.pos += 1
        return value

    def expression(self, minimum=0):
        token = self.pop()
        if token == 'NOT':
            left = ('not', self.expression(70))
        elif token == '(':
            left = self.expression()
            self.pop(')')
        elif token == 'LED':
            self.pop('(')
            self.pop('LADDR')
            self.pop(':=')
            address = self.expression()
            self.pop(',')
            self.pop('LED')
            self.pop(':=')
            number = self.expression()
            self.pop(')')
            left = ('led', address, number)
        elif self.peek() == '(':
            self.pop('(')
            arg = self.expression()
            self.pop(')')
            left = ('convert', token, arg)
        elif token.startswith(('#','"')):
            left = ('var', token.removeprefix('#'))
        elif token in ['TRUE', 'FALSE']:
            left = ('literal', token == 'TRUE')
        elif token.startswith('WSTRING#'):
            left = ('literal', token.split("'", 1)[1][:-1])
        elif '#' in token:
            value = token.split('#', 1)[1]
            left = ('literal', int(value[3:], 16) if value.startswith('16#') else int(value))
        else:
            left = ('literal', int(token))
        precedence = {'OR': 10, 'XOR': 20, 'AND': 30, '=': 40, '<>': 40,
                      '<': 40, '>': 40, '<=': 40, '>=': 40, '+': 50, '-': 50, 'MOD': 60}
        while self.peek() in precedence and precedence[self.peek()] >= minimum:
            operator = self.pop()
            right = self.expression(precedence[operator] + 1)
            left = ('binary', operator, left, right)
        return left

    def statements(self, stops=(), case_labels=False):
        result = []
        while self.peek() and self.peek() not in stops:
            if case_labels and (self.peek(1) == ':' or self.peek(1) == ','):
                break
            token = self.pop()
            if token == 'IF':
                branches = []
                condition = self.expression()
                self.pop('THEN')
                branches.append((condition, self.statements(['ELSIF', 'ELSE', 'END_IF'])))
                while self.peek() == 'ELSIF':
                    self.pop()
                    condition = self.expression()
                    self.pop('THEN')
                    branches.append((condition, self.statements(['ELSIF', 'ELSE', 'END_IF'])))
                fallback = []
                if self.peek() == 'ELSE':
                    self.pop()
                    fallback = self.statements(['END_IF'])
                self.pop('END_IF')
                self.pop(';')
                result.append(('if', branches, fallback))
            elif token == 'CASE':
                condition = self.expression()
                self.pop('OF')
                branches = []
                while self.peek() not in ['ELSE', 'END_CASE']:
                    labels = [self.expression()]
                    while self.peek() == ',':
                        self.pop()
                        labels.append(self.expression())
                    self.pop(':')
                    branches.append((labels, self.statements(['ELSE', 'END_CASE'], case_labels=True)))
                fallback = []
                if self.peek() == 'ELSE':
                    self.pop()
                    fallback = self.statements(['END_CASE'])
                self.pop('END_CASE')
                self.pop(';')
                result.append(('case', condition, branches, fallback))
            elif token.startswith(('#','"')):
                if self.peek() == ':=':
                    self.pop()
                    expr = self.expression()
                    self.pop(';')
                    result.append(('assign', token.removeprefix('#'), expr))
                else:
                    self.pop('(')
                    args = {}
                    while self.peek() != ')':
                        name = self.pop()
                        self.pop(':=')
                        args[name] = self.expression()
                        if self.peek() != ')':
                            self.pop(',')
                    self.pop(')')
                    self.pop(';')
                    result.append(('timer', token[1:], args))
            else:
                raise ValueError('Unsupported statement: ' + token)
        return result


class Scan:
    def __init__(self, folder=None, source=None):
        folder = folder or Path(__file__).resolve().parents[1]/'source'
        self.source = source or (folder / '02_FB_LABELLER.scl').read_text(encoding='utf-8-sig')
        types = (folder / '01_Types.scl').read_text(encoding='utf-8-sig')
        self.types = {}
        self.now = 0
        self.pc_auto = False
        self.pc_marking = True
        self.pc_at = -200
        for name, body in re.findall(r'TYPE "(\w+)".*?STRUCT(.*?)END_STRUCT;', types, re.S):
            self.types[name] = body
        self.variables = {}
        self.led_status = {}
        self.wire_prefix = ''
        if '"DB_LABELLER_S7".' in self.source:
            self.wire_prefix = '"DB_LABELLER_S7".'
            self.variables['"DB_LABELLER_S7"'] = Record(
                HMI_STS=self.initial('"UDT_LABELLER_HMI_STS"'),
                HMI_DIAG=self.initial('"UDT_LABELLER_HMI_DIAG"'))
        declaration = self.source.split('\nBEGIN\n', 1)[0]
        self.temporary = []
        self.input_pins = []
        for kind, block in re.findall(r'\b(VAR_INPUT|VAR_OUTPUT|VAR_IN_OUT|VAR_TEMP|VAR)\s*\n(.*?)END_VAR', declaration, re.S):
            for name, type_name, default in self.declarations(block):
                self.variables[name] = self.initial(type_name, default)
                if kind == 'VAR_INPUT' and type_name == 'Bool':
                    self.input_pins.append(name)
                if kind == 'VAR_TEMP':
                    self.temporary.append((name, type_name, default))
        self.interface_code = None
        if 'HMI_STS_PREVIOUS' in self.variables:
            self.wire_prefix = '"DB_LABELLER_S7".'
            self.variables['"DB_LABELLER_S7"'] = Record(
                HMI_STS=self.initial('"UDT_LABELLER_HMI_STS"'),
                HMI_DIAG=self.initial('"UDT_LABELLER_HMI_DIAG"'))
            interface = (folder / '03_Interface.scl').read_text(encoding='utf-8-sig')
            caller = interface.split('FUNCTION "FC_LABELLER_S7_CALL"', 1)[1]
            declaration, body = caller.split('\nBEGIN\n', 1)
            temporary = declaration.split('VAR_TEMP', 1)[1].split('END_VAR', 1)[0]
            self.temporary.extend(self.declarations(temporary))
            output_code = body.split(');\n', 1)[1].split('END_FUNCTION', 1)[0]
            interface_parser = Parser(output_code)
            self.interface_code = interface_parser.statements()
            assert interface_parser.pos == len(interface_parser.tokens)
        parser = Parser(self.source.split('\nBEGIN\n', 1)[1].split('END_FUNCTION')[0])
        self.code = parser.statements()
        assert parser.pos == len(parser.tokens)

    @staticmethod
    def declarations(body):
        body = re.sub(r'//[^\n]*', '', body)
        return re.findall(r'(\w+)\s*:\s*("\w+"|\w+(?:\[\d+\])?)\s*(?::=\s*([^;]+))?;', body)

    def initial(self, type_name, default=''):
        if type_name.startswith('"'):
            return Record(**{name: self.initial(typ, value)
                             for name, typ, value in self.declarations(self.types[type_name.strip('"')])})
        if type_name == 'TON_TIME':
            return Ton()
        if default:
            return self.evaluate(Parser(default).expression())
        if type_name == 'Bool':
            return False
        return '' if type_name.startswith('WString') else 0

    def get(self, path):
        parts = path.split('.')
        value = self.variables[parts[0]]
        for part in parts[1:]:
            value = getattr(value, part)
        return value

    def set(self, path, value):
        parts = path.split('.')
        if len(parts) == 1:
            self.variables[path] = deepcopy(value)
        else:
            parent = self.get('.'.join(parts[:-1]))
            setattr(parent, parts[-1], deepcopy(value))

    def evaluate(self, expr):
        kind = expr[0]
        if kind == 'literal':
            return expr[1]
        if kind == 'var':
            return self.get(expr[1])
        if kind == 'not':
            return not self.evaluate(expr[1])
        if kind == 'convert':
            assert expr[1] in ['DWORD_TO_UDINT', 'UDINT_TO_DWORD', 'UDINT_TO_DINT', 'DINT_TO_TIME']
            return self.evaluate(expr[2])
        if kind == 'led':
            address, number = self.evaluate(expr[1]), self.evaluate(expr[2])
            assert address == 50 and number in (1, 2), (address, number)
            return self.led_status.get(number, 0)
        op, a, b = expr[1], self.evaluate(expr[2]), self.evaluate(expr[3])
        return {'OR': lambda: a or b, 'AND': lambda: a and b, 'XOR': lambda: a ^ b,
                '=': lambda: a == b, '<>': lambda: a != b, '<': lambda: a < b,
                '>': lambda: a > b, '<=': lambda: a <= b, '>=': lambda: a >= b,
                '+': lambda: a + b, '-': lambda: a - b, 'MOD': lambda: a % b}[op]()

    def execute(self, statements):
        for node in statements:
            if node[0] == 'assign':
                self.set(node[1], self.evaluate(node[2]))
            elif node[0] == 'timer':
                self.get(node[1]).call(self.now, **{k: self.evaluate(v) for k, v in node[2].items()})
            elif node[0] == 'if':
                body = node[2]
                for condition, branch in node[1]:
                    if self.evaluate(condition):
                        body = branch
                        break
                self.execute(body)
            elif node[0] == 'case':
                value, body = self.evaluate(node[1]), node[3]
                for labels, branch in node[2]:
                    if value in [self.evaluate(label) for label in labels]:
                        body = branch
                        break
                self.execute(body)

    def publish_pc(self, marking=True, automatic=True, epoch=None):
        cmd = self.get('HMI_CMD')
        cmd.PcStateRevision = (cmd.PcStateRevision + (cmd.PcStateRevision % 2) + 2) % 2**32
        cmd.PcHeartbeat = (cmd.PcHeartbeat + 1) % 2**32
        cmd.PcRunEpoch = self.get('EpochCounter') if epoch is None else epoch
        cmd.PcMarkingEnabled = marking
        cmd.PcAutomaticEnabled = automatic
        return self

    def advance_pc(self):
        if self.pc_auto and self.now - self.pc_at >= 200:
            self.publish_pc(marking=self.pc_marking)
            self.pc_at = self.now

    def scan(self, elapsed=10):
        self.now += elapsed
        self.advance_pc()
        for name, typ, value in self.temporary:
            self.variables[name] = self.initial(typ, value)
        if self.interface_code is not None:
            self.set('HMI_STS_PREVIOUS', self.status)
        self.execute(self.code)
        if self.interface_code is not None:
            self.set('NextStatus', self.get('HMI_STS'))
            self.set('NextDiag', self.get('HMI_DIAG'))
            self.execute(self.interface_code)
        assert not (self.get('ForwardValve') and self.get('BackValve')), 'Conflicting valve commands'
        assert self.get('BackValve') == (self.get('Enable') and not self.get('ForwardValve')), 'Upward hold changed outside Enable or descent'
        if self.get('Fault'):
            assert not any(self.get(name) for name in ('Blow', 'Vacuum', 'ForwardValve',
                                                      'PrintPermit', 'AppliedPulse')), 'Fault left an output active'
        return self

    def wait(self, ms):
        for _ in range(ms // 10 + 1):
            self.scan()
        return self

    def command(self, code, job=1, epoch=None, revision=None, token=None):
        cmd = self.get('HMI_CMD')
        cmd.CommandRevision = (cmd.CommandRevision + (cmd.CommandRevision % 2) + 2) % 2**32 if revision is None else revision
        cmd.CommandCode, cmd.JobSequence = code, job
        cmd.RunEpoch = self.get('EpochCounter') if epoch is None else epoch
        cmd.ContractToken = cmd.CommandRevision ^ 0x504C0004 if token is None else token
        return self.scan()

    @property
    def status(self):
        return self.get(self.wire_prefix+'HMI_STS')

    @property
    def diag(self):
        return self.get(self.wire_prefix+'HMI_DIAG')


def started():
    plc = Scan()
    plc.set('Enable', True)
    plc.set('Home', True)
    plc.set('FirstScan', True)
    plc.scan()
    assert not plc.status.Fault and not plc.status.Ready
    plc.set('FirstScan', False)
    plc.pc_auto = True
    plc.wait(220)
    assert plc.status.CycleState == 0 and plc.status.Ready
    return plc

