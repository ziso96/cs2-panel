<?php
// CS2 Panel — brauzer demosu.
// In the real app, app/panel.html is served by CS2Panel.exe's local server (GSI data from the game, records, OCR).
// Here the same panel opens as is, and the server is replaced in the browser by fake (demo) match data.
declare(strict_types=1);

$app = __DIR__ . '/app';
$html = file_get_contents($app . '/panel.html');
if ($html === false) {
    http_response_code(500);
    exit('app/panel.html not found.');
}

$names = function (string $dir, string $pattern): array {
    $out = [];
    foreach (glob($dir . '/' . $pattern) ?: [] as $f) {
        $out[] = pathinfo($f, PATHINFO_FILENAME);
    }
    sort($out);
    return $out;
};
$files = fn(string $dir): array => array_values(array_map('basename', array_filter(glob($dir . '/*') ?: [], 'is_file')));

$demo = [
    'equipment' => $names($app . '/icons/equipment', '*.svg'),
    'agents' => $names($app . '/icons/agents', '*.png'),
    'sounds' => $files($app . '/sounds'),
];

// The panel requests paths from the server root (/icons/...); the demo points them to the app/ folder.
$html = preg_replace("#(['\"])/(icons|maps|sounds|roundshots)/#", '$1app/$2/', $html);

$shim = '<script>window.CS2_DEMO = ' . json_encode($demo, JSON_UNESCAPED_SLASHES) . ";</script>\n"
      . '<script src="demo/demo-server.js"></script>' . "\n";

// The demo script must load BEFORE the panel's own scripts.
$pos = stripos($html, '<script');
$html = $pos === false ? $html . $shim : substr_replace($html, $shim, $pos, 0);

// The demo starts muted; sound turns on only when the user presses the button.
$btn = 'font:inherit;color:#fff;background:rgba(255,255,255,.14);border:0;border-radius:999px;padding:3px 10px;cursor:pointer';
$banner = '<div style="position:fixed;left:50%;bottom:10px;transform:translateX(-50%);z-index:99999;display:flex;gap:8px;align-items:center;'
        . 'background:rgba(0,0,0,.75);color:#fff;font:13px system-ui,sans-serif;padding:5px 8px 5px 14px;border-radius:999px;white-space:nowrap">'
        . 'Demo mode: simulated match data'
        . '<button type="button" id="demoSound" style="' . $btn . '">🔇 Sound: off</button>'
        . '<button type="button" id="demoRestart" hidden style="' . $btn . '">↻ Restart match</button>'
        . '<a href="../" style="color:#ff8a1f;padding-right:6px">← All projects</a></div>';
$html = preg_replace('#</body>#i', $banner . '</body>', $html, 1);

header('Content-Type: text/html; charset=utf-8');
echo $html;
