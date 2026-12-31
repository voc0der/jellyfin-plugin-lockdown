// Added to Jellyfin Web's page for strangers, without these comments. Plugins' scripts are left out of that
// page, so once someone has signed in there it is loaded again, and then has them. The request before that
// tells Lockdown that they are signed in. Loaded again too early, Jellyfin Web would stay on its sign-in screen. If
// their address keeps changing, it does this once a minute at most.
(function () {
    var timer = setInterval(function () {
        var client = window.ApiClient;
        if (!client || !client.accessToken || !client.accessToken() || /^#!?\/(login|selectserver|addserver|forgotpassword)/.test(location.hash)) {
            return;
        }

        clearInterval(timer);
        var last = Number(sessionStorage.getItem('reloaded')) || 0;
        if (Date.now() - last > 60000) {
            client.getJSON(client.getUrl('Users/Me')).then(function () {
                sessionStorage.setItem('reloaded', Date.now());
                location.reload();
            });
        }
    }, 250);
}());
