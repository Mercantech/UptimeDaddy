import { useEffect, useState } from "react";
import {
  Activity, BellRing, Check, CircleAlert, CircleCheck, Database, Globe,
  History, Pause, Play, RotateCcw, Timer,
} from "lucide-react";
import "./check-demo.css";

const steps = [
  {
    label: "Monitor", icon:Globe, title:"Du vælger, hvad der tæller",
    text: "Vi følger en tænkt hjemmeside hvert minut. Monitoren forventer et HTTP-svar med koden 200. Det er den regel, de næste tjek bliver målt på.",
  },
  {
    label: "API", icon:Database, title:"Tjekket kommer med på listen",
    text: "API’et gemmer monitoren i PostgreSQL og giver besked via MQTT. Måletjenesten henter den opdaterede liste fra det interne API.",
  },
  {
    label: "Måling", icon:Timer, title:"Hvor går tiden hen?",
    text: "Måletjenesten bruger Ruby og curl til at besøge siden. I begge eksempler går det meste af tiden med at vente på den første byte fra serveren.",
  },
  {
    label: "Historik", icon:History, title:"Svaret bliver til historik",
    text: "Resultatet kommer tilbage via MQTT. API’et gemmer målingen, så driftsoverblikket kan vise svartider og oppetid sammen med tidligere tjek.",
  },
  {
    label: "Status", icon:BellRing, title:"Alt er i drift",
    text: "Hjemmesiden sender den forventede kode 200. Overblikket viser grøn status, og monitoren fortsætter med næste tjek om et minut.",
  },
];

const outage = {
  title:"Vagten får besked",
  text: "Fejlen fortsætter, og UptimeDaddy åbner en hændelse. Vagtplan, vedligeholdelse og alarmregler afgør, hvem der får besked. Her går alarmen til vagten via Discord.",
};

const examples = [
  { code:200, label:"I drift", times:[12, 21, 33, 72, 10] },
  { code:503, label:"Nedbrud", times:[12, 21, 33, 206, 3] },
];
const phases = ["DNS", "Forbindelse", "TLS", "Ventetid", "Download"];

function Sample({ step, sample }) {
  const failed = sample.code !== 200;
  const total = sample.times.reduce((sum, value) => sum + value, 0);
  const StatusIcon = failed ? CircleAlert : CircleCheck;
  return <div className="demo-sample" data-failure={failed}>
    <div className="demo-address"><Globe aria-hidden="true"/>butik.example<span>HTTP {sample.code}</span></div>
    {step === 0 && <dl className="demo-fields">
      <div><dt>Metode</dt><dd>GET /</dd></div>
      <div><dt>Interval</dt><dd>60 sek.</dd></div>
      <div><dt>Forventet svar</dt><dd>HTTP 200</dd></div>
    </dl>}
    {step === 1 && <ul className="demo-receipt">
      <li><Check aria-hidden="true"/>Monitor gemt i databasen</li>
      <li><Check aria-hidden="true"/>Besked sendt via MQTT</li>
      <li><Check aria-hidden="true"/>Tjek hentet af måletjenesten</li>
    </ul>}
    {step === 2 && <div className="demo-timing">
      {sample.times.map((ms, i) => <div key={phases[i]}>
        <span>{phases[i]}</span><i style={{width:(100 * ms / total) + "%"}}/><b>{ms} ms</b>
      </div>)}
      <strong>I alt {total} ms</strong>
    </div>}
    {step === 3 && <div className="demo-history">
      <strong>{total} ms</strong>
      <div aria-hidden="true">{Array.from({ length:24 }, (_, i) => <i key={i}/>)}</div>
      <span>{failed ? "23 af 24 tjek i drift" : "24 af 24 tjek i drift"}</span>
    </div>}
    {step === 4 && <div className="demo-outcome">
      <StatusIcon aria-hidden="true"/>
      <strong>{failed ? "Hændelse åbnet" : "Alle tjek bestået"}</strong>
      <span>{failed ? "HTTP 503 · Discord-alarm" : "HTTP 200 · Ingen alarm"}</span>
    </div>}
  </div>;
}

export default function CheckDemo() {
  const [step, setStep] = useState(0);
  const [sample, setSample] = useState(examples[0]);
  const [playing, setPlaying] = useState(false);
  const last = step === steps.length - 1;
  const selected = last && sample.code !== 200 ? outage : steps[step];

  useEffect(() => {
    if (!playing || last) return;
    const timer = setTimeout(() => {
      setStep(step + 1);
      if (step + 1 === steps.length - 1) setPlaying(false);
    }, 5000);
    return () => clearTimeout(timer);
  }, [playing, step, last]);

  function play() {
    if (last) setStep(0);
    setPlaying(!playing);
  }

  return <section className="check-demo dev-section" aria-labelledby="demo-title">
    <div className="dev-heading">
      <h2 id="demo-title">Følg et tjek</h2>
      <div className="demo-switch" role="group" aria-label="Vælg et eksempel">
        {examples.map(item => <button key={item.code} type="button" aria-pressed={sample === item}
          onClick={() => setSample(item)}>
          {item.label}<span>{item.code}</span>
        </button>)}
      </div>
    </div>
    <div className="demo-frame">
      <ol className="demo-track" aria-label="Trin i et HTTP-tjek" data-playing={playing}>
        {steps.map((item, i) => <li key={item.label} data-past={i < step}>
          <button type="button" aria-current={i === step ? "step" : undefined}
            onClick={() => { setPlaying(false); setStep(i); }}>
            <span><item.icon aria-hidden="true"/></span>{item.label}
          </button>
        </li>)}
      </ol>
      <div className="demo-stage">
        <div className="demo-narration" aria-live={playing ? "off" : "polite"} aria-atomic="true">
          <span className="dev-kicker"><Activity aria-hidden="true"/>Trin {step + 1} af {steps.length}</span>
          <h3>{selected.title}</h3>
          <p>{selected.text}</p>
        </div>
        <Sample step={step} sample={sample}/>
      </div>
      <div className="demo-controls">
        <button type="button" className="ud-primary" onClick={play}>
          {playing ? <Pause/> : last ? <RotateCcw/> : <Play/>}
          {playing ? "Pause" : last ? "Afspil igen" : step === 0 ? "Afspil tjek" : "Fortsæt"}
        </button>
        <small>Simulation i browseren. Der sendes ingen kald eller alarmer.</small>
      </div>
    </div>
  </section>;
}
