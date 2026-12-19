"""Fail-closed policy for evaluator-owned manifests. No product names or command execution."""
import re

CAPABILITIES = {
    'durable-write': {'denied'},
    'recoverable-read': {'corrupt','truncated','unreadable'},
    'schema': {'version'},
    'atomic-replace': {'interrupted'},
    'serialization': {'serialization'},
    'multi-writer': {'conflict'},
}


def required(capabilities):
    result={'control'}
    for key in capabilities:
        if key not in CAPABILITIES:
            raise ValueError('missing evaluator for capability')
        result.update(CAPABILITIES[key])
    return result


def validate(capabilities, binary, receipt):
    if not re.fullmatch('[a-f0-9]{64}',binary) or receipt.get('binary')!=binary:
        raise ValueError('wrong binary')
    checks=receipt['checks']
    if not required(capabilities)<=checks.keys():
        raise ValueError('incomplete fault coverage')
    if receipt.get('passed') is not True or not all(c.get('passed') is True for c in checks.values()):
        raise ValueError('failed fault check')
    return sorted(checks)


def link(contract, source_tree, binary, adapter, tests, observations):
    if not all(re.fullmatch('[a-f0-9]{64}',d) for d in (contract,binary,adapter)) or not re.fullmatch('[a-f0-9]{40}',source_tree):
        raise ValueError('bad evidence identity')
    if type(tests)!=int or tests<1 or not observations:
        raise ValueError('missing executable evidence')
    return dict(contract=contract,tree=source_tree,binary=binary,adapter=adapter,
                targetTests=tests,observations=observations)
