import { useState } from "react";
import { BarChart, Bar, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";
import { measurementToStackSegments } from "../../util/measurementTimingSegments";

const phases = [
  ["dns", "DNS-opslag", "var(--strong)"],
  ["tcp", "TCP-forbindelse", "var(--chart-tcp)"],
  ["tls", "TLS-handtryk", "var(--chart-tls)"],
  ["wait", "Ventetid", "var(--chart-wait)"],
  ["download", "Download", "var(--chart-data)"],
];
const fmt = new Intl.NumberFormat("da-DK", { maximumFractionDigits: 2 });
const times = new Intl.DateTimeFormat("da-DK", { hour: "2-digit", minute: "2-digit", second: "2-digit" });

export default function StackedTimingChart({ measurements, detailed }) {
  const [count, setCount] = useState("30");
  const limit = Math.min(300, measurements.length);
  const items = measurements.slice(0, Math.min(limit, Math.max(1, Number(count)))).reverse().map(m => ({
    ...measurementToStackSegments(m), total: m.totalTimeMs,
    label: times.format(new Date(m.createdAt)), at: new Date(m.createdAt).toLocaleString("da-DK"),
  }));
  const series = detailed ? phases : [["total", "Svartid", "var(--strong)"]];
  if (!items.length) return <p className="ud-meta">Ingen målinger i perioden.</p>;
  return <section className="ud-chart ud-stack">
    <div className="ud-between"><h3>Svartid i millisekunder</h3>
      <label className="ud-actions">Seneste målinger
        <input type="number" min="1" max={limit} value={count === "" ? count : Math.min(limit, Number(count))}
          onChange={e => setCount(e.target.value)} onBlur={() => setCount(String(items.length))}/>
      </label>
    </div>
    <ResponsiveContainer width="100%" height={215}>
      <BarChart data={items} margin={{top: 10, left: -9, right: 12}}>
        <CartesianGrid stroke="var(--stroke)" vertical={false}/>
        <XAxis dataKey="label" minTickGap={30} tickLine={false} axisLine={false} stroke="var(--quiet)" fontSize={12}/>
        <YAxis axisLine={false} tickLine={false} stroke="var(--quiet)" fontSize={12}/>
        <Tooltip cursor={{ fill: "var(--pale)" }} labelFormatter={(_, payload) => payload?.[0]?.payload?.at}
          formatter={value => fmt.format(value) + " ms"}
          contentStyle={{backgroundColor:"var(--bg)", borderColor:"var(--stroke)", borderRadius:"var(--r)", fontSize:13}}/>
        {series.map(([key,name,color]) => <Bar key={key} name={name} dataKey={key} stackId="timing"
          fill={color} maxBarSize={34} isAnimationActive={false}/>)}
      </BarChart>
    </ResponsiveContainer>
    <div className="ud-actions">{series.map(([key,name,color]) => <small key={key}><i style={{ background: color }}/>{name}</small>)}</div>
  </section>;
}
