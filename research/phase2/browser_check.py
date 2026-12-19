from pathlib import Path
from playwright.sync_api import sync_playwright
import sys,shutil
with sync_playwright() as p:
    b=p.chromium.launch(channel='chrome')
    page=b.new_page(viewport={'width':390,'height':850})
    errors=[]
    page.on('pageerror',lambda error:errors.append(error))
    page.goto(Path(sys.argv[1]).resolve().as_uri())
    assert page.locator('#trajectory article').count()==3
    assert [r.inner_text() for r in page.locator('#trajectory b').all()]==['16 / 27','21 / 27','23 / 27']
    assert page.locator('#diagnostic tr').count()==3
    assert page.locator('#exposure tr').count()==7
    for cohort,n in [('history',25),('pilots',3),('current',None)]:
        page.select_option('#cohort',cohort)
        count=page.locator('#runs button').count()
        assert count and (n is None or count==n)
        page.locator('#runs button').first.click()
        assert page.evaluate('document.documentElement.scrollWidth')<=390
    page.select_option('#filter','rejected')
    assert page.locator('#runs button').count()>=1
    with page.expect_download() as d:page.click('#save')
    assert d.value.suggested_filename=='Modus-Phase-II.json' and not errors
    print(page.locator('#stats').inner_text())
    b.close()
