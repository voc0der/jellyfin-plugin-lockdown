// Other plugins, to install beside this one.

import { execFile } from 'node:child_process';
import { basename, join } from 'node:path';
import { promisify } from 'node:util';
import { download } from './download.mjs';
import { HARNESS_ROOT } from './stack.mjs';

// Every plugin that Modules/KnownEndpoint.cs knows, as released.
const GITHUB = 'https://github.com';
const PLUGINS = [
  {
    url: `${GITHUB}/voc0der/jellyfin-plugin-arr-calendar/releases/download/1.0.0.9/Arr_Calendar_1.0.0.9.zip`,
    sha256: 'ae1fad630f9863b06fcd3c2412a50470a420c3f71411084ab980bec7f3f7398d'
  },
  {
    url: `${GITHUB}/n00bcodr/Jellyfin-JavaScript-Injector/releases/download/4.2.0.0/Jellyfin.Plugin.JavaScriptInjector_12.0.0.zip`,
    sha256: '00413e05e6d3914b675ac615505ebe6cb1c3c4247cb9d12cf875770cbcbec5b6'
  },
  {
    url: `${GITHUB}/CodeDevMLH/Jellyfin-Seasonals/releases/download/v3.5.0.0/Jellyfin.Plugin.Seasonals.zip`,
    sha256: 'afd8f7d147c9eca9171b39fe2d40c51d6be2465b9e6c38a6e0977b717d26312a'
  },
  {
    url: `${GITHUB}/voc0der/jellyfin-plugin-seerr-integration/releases/download/1.0.0.7/Seerr_Integration_1.0.0.7.zip`,
    sha256: '8fe47aefac6cd5ed1eab875d15d988aaf187ef0fdfa437d7558fa3d1661baaa0'
  },
  {
    url: `${GITHUB}/voc0der/jellyfin-plugin-seerr-proxy/releases/download/1.0.0.18/Seerr_Proxy_1.0.0.18.zip`,
    sha256: '018768dc5ab21736d41b6adc1783e86aef2a5e0184bbf0445de1136e4c49f59b'
  },
  {
    url: `${GITHUB}/voc0der/jellyfin-plugin-sso/releases/download/1.0.0.6/SSO_Authentication_1.0.0.6.zip`,
    sha256: 'd5fff0e3f8ed4fdb184ac708d84854151e034bb8564ee80e37a3e71b0361f219'
  },
  {
    url: `${GITHUB}/voc0der/jellyfin-plugin-ytdl-material/releases/download/1.0.0.9/ytdl-material_1.0.0.9.zip`,
    sha256: 'ba4ce39ea23cfb6a06e7c3ea4e2e15bbe4d3649f194d210ef032fef4636a4035'
  },
  {
    url: `${GITHUB}/damontecres/jellyfin-plugin-wholphin/releases/download/v0.1.1.0/Jellyfin.Plugin.Wholphin.zip`,
    sha256: 'da420c1dc8c9e7c640f2bf7e2912c22c3b3c9cb7de59eba576c764143751547e'
  }
];
// The folder of one of them, ready to install.
async function unpack(plugin) {
  const zip = await download(plugin);
  const folder = join(HARNESS_ROOT, '.cache', basename(zip, '.zip'));
  await promisify(execFile)('unzip', ['-qoj', zip, '-d', folder]);
  return folder;
}

export const otherPlugins = () => Promise.all(PLUGINS.map(unpack));
