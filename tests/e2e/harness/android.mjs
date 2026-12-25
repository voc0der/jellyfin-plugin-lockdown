// Jellyfin for Android, the phone app, with each of its two built-in players.
//
// The app is a WebView around Jellyfin Web with native screens beside it, so this drives the
// WebView through Playwright and the native screens by tapping.

import { _android } from '@playwright/test';
import { ADB_PORT, PHONE } from './device.mjs';
import { openFilm, openItem, play, signInFromList } from './jellyfin-web.mjs';
import { assertPictures, assertPlays, assertWatches } from './playback.mjs';
import { CHANNELS, FILMS, until } from './stack.mjs';

const APP = 'org.jellyfin.mobile';
const CLIENT = 'Jellyfin for Android';

export const android = {
  name: 'android',
  title: 'Jellyfin for Android 2.7.3',
  device: PHONE,
  app: APP,
  apk: {
    url: 'https://github.com/jellyfin/jellyfin-android/releases/download/v2.7.3/jellyfin-android-v2.7.3-libre-release.apk',
    sha256: 'f9f4b3ab46cc9434df811194c2d4351417f4db83a4c1a0facd0a662d69533f7f'
  },

  async run({ device, stack, recorder, user }) {
    await device.launch(APP);
    await device.tapField('Host');
    await device.fill('http://127.0.0.1:8096');
    await device.tap('Connect');

    const page = await webView(device);
    await signInFromList(page, user);
    await openFilm(page, FILMS.h264.title);

    // Its default player is ExoPlayer, which the app gives the login as a header.
    await play(page);
    const integrated = await assertPlays({
      name: 'android-integrated-player', stack, recorder, client: CLIENT, user, film: 'h264',
      carries: ['Authorization header', 'playSessionId']
    });
    await device.press('BACK');
    await until('the player to close', () => page.locator('.btnPlay:visible').first().isVisible());

    const watch = async (name, carries) => {
      recorder.requests.length = 0;
      await openItem(page, stack.channels.local, CHANNELS.local);
      await play(page);
      return assertWatches({ name, stack, recorder, client: CLIENT, user, channel: stack.channels.local, method: 'Transcode', carries });
    };
    const pictures = await assertPictures({ name: 'android', recorder, client: CLIENT });
    const integratedChannel = await watch('android-integrated-player-channel', ['Authorization header']);
    await device.press('BACK');
    await until('the player to close', () => page.locator('.btnPlay:visible').first().isVisible());

    await page.evaluate(() => window.NativeInterface.openClientSettings());
    await device.tap('Video player type');
    await device.tap('Web player');
    await device.tap('OK');
    await device.see('Video player type');
    await device.press('BACK');

    // Only what the second player sends counts from here on.
    recorder.requests.length = 0;
    await openItem(page, stack.items.h264, FILMS.h264.title);
    await play(page);
    const web = await assertPlays({
      name: 'android-web-player', stack, recorder, client: CLIENT, user, film: 'h264',
      carries: ['ApiKey', 'tag']
    });

    const webChannel = await watch('android-web-player-channel', []);

    return [
      `integrated player: ${integrated}`, `integrated player, channel: ${integratedChannel}`,
      `web player: ${web}`, `web player, channel: ${webChannel}`, pictures
    ];
  }
};

async function webView(device) {
  const [phone] = (await _android.devices({ port: ADB_PORT })).filter(found => found.serial() === device.serial);
  const view = await phone.webView({ pkg: APP }, { timeout: 45_000 });
  return view.page();
}
