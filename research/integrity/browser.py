from playwright.sync_api import sync_playwright
from pathlib import Path
if __name__!='__main__': raise __import__('unittest').SkipTest('manual browser integration')
with sync_playwright() as p:
 browser=p.chromium.launch()
 page=browser.new_page(viewport={'width':390,'height':850})
 page.on('pageerror',lambda e:print(e))
 page.goto(Path('Modus-integrity.html').resolve().as_uri())
 print(page.locator('#cards').inner_text(),page.locator('#statistics').inner_text())
 print(page.evaluate("document.documentElement.scrollWidth"))
 page.select_option('#filter','passed')
 assert page.locator('#bars button').count()==4
 page.locator('#bars button').first.click()
 with page.expect_download() as dl: page.click('#download')
 print(dl.value.suggested_filename)
 page.select_option('#group','pilots')
 page.select_option('#filter','all')
 print(page.locator('#cards').inner_text())
 browser.close()
