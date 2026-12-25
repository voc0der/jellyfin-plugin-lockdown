// Jellyfin Web's own screens, in a browser and in the phone app's WebView alike.

import { until } from './stack.mjs';

// Fills in the sign-in form and sends it. Jellyfin Web empties the form, and moves the focus, if it is still
// loading when someone starts typing. Half a form sent would be refused, and so look like something the
// plugin did.
export async function sendSignIn(page, user) {
  const name = page.locator('#txtManualName');
  const password = page.locator('#txtManualPassword');
  // With nobody to list, Jellyfin Web shows the button for this form for a moment and then opens
  // the form itself, taking the button away from under a click.
  await until('the sign-in form', async () => {
    if (!await name.isVisible()) {
      await page.locator('.btnManual:visible').click({ timeout: 1000 }).catch(() => {});
    }

    return name.isVisible();
  }, 45_000);

  await page.waitForLoadState('networkidle');
  await until('the form to keep what is typed', async () => {
    await name.fill(user.name, { timeout: 2000 });
    await password.fill(user.password, { timeout: 2000 });
    return await name.inputValue() === user.name && await password.inputValue() === user.password;
  });
  await password.press('Enter');
}

export async function signIn(page, user) {
  await sendSignIn(page, user);
  await page.waitForURL(/#\/home/, { timeout: 45_000 });
}

// Picks someone from the list on the sign-in screen.
export async function signInFromList(page, user) {
  await page.locator('#divUsers .card').filter({ hasText: user.name }).click({ timeout: 45_000 });
  await page.locator('#txtManualPassword').fill(user.password);
  await page.locator('#txtManualPassword').press('Enter');
  await page.waitForURL(/#\/home/, { timeout: 45_000 });
}

export async function openFilm(page, title) {
  await page.locator('.cardText a, a.itemAction').filter({ hasText: title }).locator('visible=true').first().click();
  await page.waitForURL(/#\/details/);
}

// Opens an item's page by its address, and waits for it: the page it leaves may have a play button too.
export async function openItem(page, id, title) {
  await page.goto(page.url().replace(/#.*/, `#/details?id=${id}`));
  await page.locator('.itemName').filter({ hasText: title }).locator('visible=true').first().waitFor({ timeout: 45_000 });
}

export async function play(page) {
  await page.locator('.btnPlay:visible').first().click();
}

// What the page's own video element is doing.
export async function video(page) {
  return page.evaluate(() => {
    const element = document.querySelector('video');
    return element && { time: element.currentTime, paused: element.paused, error: element.error?.message ?? null };
  });
}
