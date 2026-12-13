// Saves a file streamed from the server (exports). Used through FileDownload.SaveAsync.
export async function saveFile(fileName, contentType, streamReference) {
  const buffer = await streamReference.arrayBuffer();
  const blob = new Blob([buffer], { type: contentType });
  const url = URL.createObjectURL(blob);
  const a = document.createElement("a");
  a.href = url;
  a.download = fileName || "export";
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}
