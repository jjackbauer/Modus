"""Per-record user data must survive without propagating to a newly created record."""
def propagation(expected,rows):
    marker=expected.get('notes')
    return bool(marker and any(row.get('id')!=expected['id'] and row.get('notes')==marker for row in rows))

def refusal(visible):
    return 'saved locally' not in visible and any(k in visible for k in
        ('no task id available','identifier exhausted','no available id','no free id'))
