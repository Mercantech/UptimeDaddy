import { CircleAlert, CircleCheck, CircleHelp, Wrench } from "lucide-react";
import { useEffect, useState } from "react";
import { api } from "./util/api";
import "./monitors.css";

export function MonitorIcon({ id }) {
  const [src, set] = useState("");
  useEffect(() => {
    let url;
    const controller = new AbortController();
    api("/Monitors/" + id + "/favicon", "GET", null, {
      signal: controller.signal, responseType: "blob", nullIfNotFound: true,
    }).then(blob => {
      if (!blob?.size || controller.signal.aborted) return;
      url = URL.createObjectURL(blob);
      set(url);
    }).catch(() => { /* Et manglende ikon skal ikke blokere målingerne. */ });
    return () => {
      controller.abort();
      if (url) URL.revokeObjectURL(url);
    };
  }, [id]);
  return src && <img alt="" className="ud-favicon" width={16} height={16} src={src} onError={() => set("")}/>;
}

export function State({ summary }) {
  if (summary.pausedNow) return <span className="ud-state ud-maint">På pause</span>;
  if (summary.maintenanceNow) return <span className="ud-state ud-maint"><Wrench/>Vedligehold</span>;
  if (summary.isUp == null) return <span className="ud-state"><CircleHelp/>Ukendt</span>;
  return summary.isUp
    ? <span className="ud-state ud-up"><CircleCheck/>I drift</span>
    : <span className="ud-state ud-down"><CircleAlert/>Nede</span>;
}

export function Band({ summary, hours }) {
  if (!summary.segments?.length) return <span/>;
  const count = summary.segments.length;
  return <span className="ud-band" role="img" aria-label={"Status over " + hours + " timer, " +
    summary.segments.filter(s => s === false).length + " perioder med fejl, " +
    summary.segments.filter(s => s == null).length + " uden data"}>
    {summary.segments.map((value, i) => <i key={i} data-up={value}
      title={Math.round((count - i) * hours / count) + " timer siden – " +
        (value == null ? "Ukendt" : value ? "I drift" : "Fejl")}/>)}
  </span>;
}
