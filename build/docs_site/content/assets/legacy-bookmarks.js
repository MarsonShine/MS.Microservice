// The former hand-written landing pages now live beside the generated catalogues.
if (location.hash && !document.getElementById(decodeURIComponent(location.hash.slice(1)))) {
  const path = location.pathname;
  const mount = "/MS.Microservice/";
  if ([mount, mount + "index.html", mount + "docs/", mount + "docs/index.html"].includes(path)) {
    const guide = path.startsWith(mount + "docs/") ? "guide.html" : "project.html";
    location.replace(guide + location.search + location.hash);
  }
}
