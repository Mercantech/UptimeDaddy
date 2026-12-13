import { ArrowRight, Coffee, Heart, Play } from "lucide-react";
import { Link } from "react-router-dom";
import Daddy from "../Daddy";
import { DEV_YOUTUBE_URL, DEVELOPERS } from "../util/credits";
import GitHubMark from "./GitHubMark";
import "./CreditsBanner.css";

export function ContributionArt({ person }) {
  return <div className="credits-art" data-person={person.slug} aria-hidden="true">
    <span/>
  </div>;
}

export function ProfileSource({ person }) {
  if (!person.github) return null;
  return <a className="credits-github" href={person.github} target="_blank" rel="noopener noreferrer"
    aria-label={person.name + " på GitHub"} title={person.name + " på GitHub"}>
    <GitHubMark/><span>GitHub</span>
  </a>;
}

export default function CreditsBanner() {
  return <>
    <header className="developers-intro">
      <div>
        <p className="credits-from"><Coffee aria-hidden="true"/>En hilsen fra UptimeDaddy</p>
        <h1>
          <a href={DEV_YOUTUBE_URL} target="_blank" rel="noopener noreferrer"
            title="Se hilsenen på YouTube fra 4:08" className="credits-easter-egg-link">
            Skud ud til udviklerne{" "}
            <span className="credits-heart" aria-hidden="true"><Heart/><Play/></span>
          </a>
        </h1>
        <p className="credits-letter">Daniel, Kevin og Kim gav mig liv under deres H5-forløb på Mercantec. Mathias har holdt mig kørende lige siden. Kaffen giver jeg.</p>
      </div>
      <figure className="credits-mascot">
        <Daddy variant="desk" alt="UptimeDaddy med krone og kaffe ved sit dashboard"/>
        <figcaption>UptimeDaddy-figuren er skabt af <Link to="/developers/daniel">Daniel</Link></figcaption>
      </figure>
    </header>

    <ul className="credits-team" aria-label="Holdet bag UptimeDaddy">
      {DEVELOPERS.map(person => <li className="credits-card" key={person.slug}>
        <ContributionArt person={person}/>
        <div className="credits-copy">
          <h2>
            <Link id={"profil-" + person.slug} to={"/developers/" + person.slug} className="credits-link"
              aria-describedby={"bidrag-" + person.slug}>
              {person.name}<ArrowRight aria-hidden="true"/>
            </Link>
          </h2>
          <p id={"bidrag-" + person.slug} className="credits-role">{person.tagline}</p>
          <p className="credits-thanks">{person.thanks}</p>
        </div>
        <ProfileSource person={person}/>
      </li>)}
    </ul>
  </>;
}
