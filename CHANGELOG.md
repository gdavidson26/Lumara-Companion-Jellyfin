# Changelog: Lumara Companion for Jellyfin

All notable changes to Lumara Companion for Jellyfin, newest first. Versions follow
[Semantic Versioning](https://semver.org). Each release on
[GitHub Releases](https://github.com/gdavidson26/Lumara-Companion-Jellyfin/releases) is tagged
`v<version>` and has one zip per Jellyfin version (`.12` for Jellyfin 12, `.11` for 10.11).

## 1.5.2 (2026-12-31)

### Fixes

- **Subtitles:** Downloading a Bazarr subtitle you already have finishes in seconds. It used to end after a minute with a message that it couldn't be added.

## 1.5.1 (2026-12-31)

### Fixes

- **Subtitles:** "Find subtitles" in the player now searches through Bazarr when it's linked. Before, only Jellyfin's own subtitle plugins were asked, so with just Bazarr set up nothing was ever found.

## 1.5.0 (2026-12-31)

### Features

- **Plugin settings in Lumara:** Lumara Web can show any plugin's settings page without leaving Lumara.
- **Jellystat:** Link Jellystat and Lumara's Now playing screen shows viewing history for admins: who watches, what they watch, and how it plays. Viewers' addresses are never passed on.

### Improvements

- **Settings in Lumara:** Everything on the plugin's settings page can be set in Lumara too, under Server, from a TV as well.
- **Settings page:** The plugin's page in Jellyfin's dashboard has a new look, in seven short parts instead of one long list.

## 1.4.3 (2026-12-31)

### Improvements

- **Lumara Web:** The app your server hosts lets people change who's watching from the menu under their name, without a password. Signing out asks first.

### Fixes

- **Quick Connect:** Lumara's approval page asks who a TV's code is for and names them on the button, so scanning with someone else's phone no longer signs the TV in as the wrong person.
- **Plugins:** Removing a plugin in Lumara starts on Remove, so pressing OK twice removes it, and the selection then moves to Restart.

## 1.4.2 (2026-12-31)

### Improvements

- **Lumara Web:** In the app your server hosts, opening a title flips its poster over like a card, with the title's wide picture on the back. The card waits until the device has drawn it, so slower devices show the whole flip.

## 1.4.1 (2026-12-30)

### Improvements

- **Lumara Web:** The app your server hosts opens a title by turning its poster into the page's picture, updates plugins with two presses of OK, and puts critics' scores back in their place. The full list is in Lumara under Settings > About.

### Fixes

- **Quick Connect:** In Replace mode, a Quick Connect code scanned from a Lumara app opens in Lumara instead of the standard web app. It works with the Lumara apps people already have installed.

## 1.4.0 (2026-12-30)

### Improvements

- **Lumara Web 1.2:** The app your server hosts gets a Lower quality button for slow connections, picture and sound badges in the player, and the age rating when a film starts. The full list is in Lumara under Settings > About.
- **Requests:** a request that isn't in the library yet comes with its release dates: a film's cinema and digital dates from Radarr, a show's next episode from Sonarr, and Seerr's own dates for what they don't know.

## 1.3.0 (2026-12-29)

### Features

- **Branding:** The accent color you pick for your server can now be any of Lumara's 15 colors, including pink, rose, red, teal and lime.

### Improvements

- **Lumara Web 1.1:** The app your server hosts gets favorite languages, two subtitle languages at once, a sleep timer, a new navigation bar and smoother artwork. The full list is in Lumara under Settings > About.
- **Updates:** Lumara can show what a new version changes before it's installed, and the plugin catalogue lists the changes instead of only a link.

### Fixes

- **Discover:** Studio logos that are one filled shape, such as Warner Bros., show their letters instead of a blank shield.

## 1.2.1 (2026-12-27)

### Fixes

- **Lumara Web playback:** The plugin now carries Lumara Web 1.0.1. Leaving a film or episode whose sound or picture was being converted no longer puts your saved place back to where you started watching.

## 1.2.0 (2026-12-25)

### Features

- **Lumara Web 1.0:** The plugin now carries Lumara Web 1.0.
- **Lumara Web when things go wrong:** If the server stops answering, Lumara Web says so, keeps what's on screen and carries on by itself when the server is back; if your sign-in ends, it asks you to sign in again and returns you to the same screen; a video that won't play explains why and can switch to a converted stream.
- **Lumara Web dates:** Dates, times and decimals follow your device's language and region.

### Fixes

- **Lumara Web playback:** Subtitles go away as soon as you turn them off, HDR and Dolby Vision films keep their original picture when only the sound needs converting, and the arrow keys no longer skip rows.
- **Ratings:** TMDB scores from MDBList show out of 10 (6.4), not out of 100 (64.0).
- **Discover with a parental limit:** Trending, popular and upcoming rows now each have their own titles. They all showed the same list for people with a rating limit.

## 1.1.0 (2026-11-29)

### Features

- **Identify posters:** Lumara's Identify dialog can show each match's poster. The plugin fetches TMDB and TheTVDB images for it, so devices still only talk to your server.
- **Updates:** Lumara can ask whether a newer Companion plugin (and with it Lumara Web) is in your server's plugin catalogue, and admins can turn on Jellyfin's automatic updates for the plugin from Lumara. The plugin only asks the catalogue when someone checks.
- **Apply defaults to everyone:** Admins can apply the default Lumara settings to everyone, which clears people's own choices for just those settings.
- **Networks and studios:** Lumara can browse Seerr by TV network and film studio, with their logos, and link a title to its network or studio.
- **OMDb:** Add an OMDb key to show awards on title pages, plus IMDb, Rotten Tomatoes and Metacritic scores when MDBList isn't set up.
- **Sign-in banner:** Upload a wide picture for the back of the Lumara sign-in screen, next to the logo in Branding.
- **Household:** A new switch lets everyone see who is watching what in Lumara, not just admins. It shows names and titles, never devices or addresses, skips titles a person isn't allowed to see, and anyone can opt out.
- **List rows:** Lumara can show Home rows built from public MDBList and TMDB lists. The server fetches each list with its own key every few hours and gives each person the titles they have.

### Improvements

- **Lumara Web sign-in:** On a server reached over plain http, the sign-in screen offers "Keep me signed in on this device", so Lumara Web no longer asks you to sign in again after every reload. Settings > Privacy can forget saved sign-ins.
- **Lumara Web server tools:** Admins can manage the server from Lumara Web: overview, scheduled tasks, logs, plugins and the catalogue, users, devices, API keys, libraries, playback and transcoding, networking and backups.
- **Lumara Web settings sync:** Your Lumara settings follow you to every browser and device signed in to this server, and admins can set defaults for everyone.
- **Lumara Web player:** Volume control, hold for 2x speed, Shift+1 to 9 to jump through a title, frame step, picture-in-picture, and subtitle font, color and position with a live preview.
- **Lumara Web extras:** Kid profiles with a device PIN, in-app notifications, search by type, a random "Pick something", and a theme that follows your system's light or dark setting.

### Fixes

- **Lumara stays on:** In Replace mode, a browser that switched to the standard app always gets the "Back to Lumara" button, even when the button is turned off for others. Before, it could be stuck on the standard app until its cookies were cleared.
- **Caching:** The main page is never cached by the browser or a reverse proxy, so nobody is shown the standard app (or Lumara) because someone else's choice was cached.
- **Back to Lumara:** The button switches back without leaving the standard app in the browser history, so Back doesn't land on it again.
- **Library access:** Ratings, "in your library" links on Seerr titles and title lookups now also check that the person can open the title's library, not just its parental rating, so nobody learns about titles in a library they don't have.
- **Reviews:** Reviews can only be read or written for titles the person can see, and only for real titles. Before, anyone signed in could read reviews of titles in libraries they don't have, or store reviews against made-up ids.

## 1.0.2 (2026-11-12)

### Features

- **Lumara Web recommendations:** The Lumara Web that comes with the plugin has three new Home rows built from what each person watches: Recommended for you, Because you watched, and Your kind of evening. They're worked out in the browser and kept there; nothing about them is stored on your server or sent anywhere else.

### Improvements

- **Licenses:** The Lumara Web files that come with the plugin are now open source under the Mozilla Public License 2.0, and the licenses of the libraries inside them are included.
- **Catalogue picture:** The plugin's picture in Jellyfin's plugin catalogue shows the new Lumara logo.
- **Lumara Web logo:** Lumara Web shows the new logo while it starts and signs you back in, and uses the L mark in its top bar, browser tab and home-screen icon.

### Fixes

- **Lumara Web lists:** Hiding a title, turning on Spoiler Guard or saving a bookmark from a poster's menu is now saved to your server, so a hidden title no longer comes back after a reload.
- **Lumara Web spelling:** "Favorites" is spelled the same way everywhere.

## 1.0.1 (2026-10-19)

### Fixes

- **Integration changes:** a new address, API key or password now takes effect straight away; the calendar and app details no longer show results from the old settings for a few minutes.
- **qBittorrent:** changing the password signs in again, so a wrong password is reported instead of the old session being reused.

## 1.0.0 (2026-10-19)

### Features

- **Web app modes:** pick Off, Side by side or Replace in the dashboard. In Replace mode Lumara opens at your server's address, anyone can switch back to the standard Jellyfin app, and the standard app always stays reachable at /web/?stock=1.
- **Integration settings:** enter addresses and API keys for Seerr, Radarr, Sonarr, Lidarr, Bazarr, Prowlarr, Shoko, Jellystat, TMDB, MDBList, qBittorrent and SABnzbd, and test each connection. They're encrypted on your server and never sent back out, not even to the settings page.
- **Settings that follow you:** each person's Lumara settings are kept on your server and carried between their devices. Admins can set defaults for everyone.
- **Bookmarks, hidden titles and Spoiler Guard:** each person's lists are kept on your server, private to them, so they're the same on every device.
- **Reviews:** people on your server can rate and review titles for each other. Each person changes only their own review; admins can remove any.
- **Maintenance notice:** set a message, a start and end time, how early the countdown appears, and whether only admins can use the server meanwhile. Admins are never locked out, and playback progress is still saved for everyone else.
- **Branding:** set the server name, a sign-in message, an accent colour from Lumara's palette and a logo (PNG, JPEG or WebP up to 512 KB) for Lumara's sign-in screen.
- **Ratings and availability:** with MDBList or TMDB keys saved, Lumara apps get scores and where-to-watch information through your server. The keys stay on the server and results are cached for 12 hours.
- **Seerr requests:** people request films and shows (whole shows or single seasons, in 4K where allowed) from Lumara with their own Seerr account, without signing in to Seerr. Seerr's permissions, request limits and auto-approval apply as usual.
- **Discovery:** trending, popular and upcoming titles, genres and networks, recommendations and similar titles come from Seerr. Searching with a year ("Dune 1984") finds that year's title.
- **Problem reports:** anyone can report a problem with a film, season or episode, comment on it, and admins can mark it fixed. Reports go to Seerr's issue list.
- **Watchlist:** a watchlist for library titles and titles you don't have yet. With Seerr set up it stays in step with each person's Seerr watchlist in both directions.
- **Auto-requests:** optionally request the next season when someone finishes a show's newest season, or the next film in a collection. Off by default; each person can turn it off for themselves.
- **Calendar:** upcoming episodes, films and albums from Sonarr, Radarr, Lidarr and Shoko in one list, for admins or everyone.
- **Downloads:** what's downloading, from the Sonarr, Radarr and Lidarr queues and from qBittorrent and SABnzbd. Admins see everything; others see their own requests.
- **Tools for admins:** what Radarr, Sonarr and Bazarr know about a title (quality profile, files, tags, missing subtitles), a search or subtitle search on demand, links to the apps, the apps' health with Prowlarr's failing indexers, and Jellystat's most watched lists.
- **Tags from the *arr apps:** a nightly task copies Sonarr, Radarr and Lidarr tags onto matching titles, with a prefix so your own tags are never touched.
- **Seerr accounts:** see every Jellyfin user next to their Seerr account and permissions, with warnings worth a look, and add people to Seerr in one step.
- **Parental limits:** accounts with a parental limit only see discovery titles, title pages and calendar entries within that limit.

### Improvements

- **TMDB keys:** both kinds of TMDB key work now, the API read token and the shorter v3 API key, including in the connection test.
- **Images through your server:** posters for titles that aren't in the library load through your server, so TVs and phones never contact TMDB or your *arr apps directly.
