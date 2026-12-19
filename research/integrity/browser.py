from playwright.sync_api import sync_playwright
from pathlib import Path

with sync_playwright() as p:
 browser=p.chromium.launch(channel='chrome')
 page=browser.new_page(viewport={'width':390,'height':850})
 page.on('pageerror',lambda e:print(e))
 page.goto(Path('Modus-integrity.html').resolve().as_uri())
 print(page.locator('#cards').inner_text(),page.locator('#statistics').inner_text())
 assert page.evaluate("document.documentElement.scrollWidth") <= 390
 page.select_option('#filter','passed')
 assert page.locator('#bars button').count()==4
 page.locator('#bars button').first.click()
 with page.expect_download() as dl: page.click('#download')
 print(dl.value.suggested_filename)
 page.select_option('#group','pilots')
 page.select_option('#filter','all')
 print(page.locator('#cards').inner_text())
 assert page.locator('#bars button').count()==3
 assert 'Single rebuild Linux' in page.locator('#faults th').all_text_contents()
 page.locator('#bars button').last.click()
 assert 'Including prior design' in page.locator('#detail').inner_text()
 assert page.evaluate("document.documentElement.scrollWidth") <= 390
 browser.close()
