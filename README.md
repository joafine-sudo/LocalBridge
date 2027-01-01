# LocalBridge website

Static multi-page website. Open `index.html` to preview.

## Pages
- `index.html` — Home only
- `how-it-works.html` — sharing workflow and current `/local` route
- `networks.html` — Wi-Fi/LAN and virtual-network reachability
- `security.html` — HTTP, network tunnels and encryption distinctions
- `downloads.html` — GitHub release destination
- `styles.css` — shared responsive design system

## Important implementation note
This website documents the current address format supplied for LocalBridge:
`http://IP:PORT/local`.

A token URL such as `http://IP:PORT/e3db2027` is described only as a possible future feature. It is not implemented by this static website; it requires corresponding routing, token generation, validation, expiry/revocation and file-session changes in the C# application.

The website does not claim that LocalBridge itself provides end-to-end encryption. Plain HTTP does not encrypt application data. A virtual network may protect traffic within its tunnel, depending on its implementation and configuration.

## Publish
Upload the contents of this folder to the GitHub Pages publishing source. Keep all HTML files and `styles.css` together.
