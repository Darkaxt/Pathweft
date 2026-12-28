//! AMB-11, AMB-26: the light map as it is stored and as pages may change it. Areas, turns, groups' names and what is switched on
//! are the owner's; which light is which is not. After `validatedLayout` of Darkaxt/OpenRGB-Ambient at 2fb7f47.
use crate::{
    config::{read_map, refused, Place, MOST_LIGHTS},
    devices::plan::Plan,
};
use serde_json::{json, Value};
use std::io;

/// Another page has saved meanwhile. Pathweft looks for these words, reads the state again and repeats the change.
pub const CHANGED: &str = "the settings were changed in another window; look at them again";

fn id(of: &Value) -> &str {
    of["id"].as_str().unwrap_or_default()
}

pub fn find<'a>(map: &'a [Value], wanted: &str) -> Option<&'a Value> {
    map.iter().find(|l| id(l) == wanted)
}

/// How many single lights an entry has.
pub fn count(of: &Value) -> usize {
    of["regions"].as_array().map_or(0, Vec::len)
}

/// A light that is new to the map gets its usual place. False: there is no room for it.
pub fn join(map: &mut Vec<Value>, new: &str, plan: &Plan) -> bool {
    if map.iter().map(count).sum::<usize>() + plan.leds.len() > MOST_LIGHTS {
        return false;
    }
    map.push(plan.json(new));
    true
}

/// The entry as a new light would have it, with the names and groups it has now.
/// `Value::Null` when no matching plan is known (AMB-40).
pub fn standard(now: &Value, plan: Option<&Plan>) -> Value {
    let Some(plan) = plan.filter(|p| p.leds.len() == count(now)) else { return Value::Null };
    standard_from(now, &plan.json(id(now)))
}

/// Same as `standard`, from a stored baseline plan JSON.
pub fn standard_from(now: &Value, baseline: &Value) -> Value {
    if count(baseline) != count(now) {
        return Value::Null;
    }
    let mut entry = now.clone();
    entry["regions"] = baseline["regions"].clone();
    entry["enabled"] = json!(true);
    if let Some(all) = entry.as_object_mut() {
        all.remove("rotation_quarters");
    }
    for group in entry["groups"].as_array_mut().into_iter().flatten() {
        group["enabled"] = json!(true);
        let same = |g: &&Value| ["id", "first", "count"].iter().all(|key| g[*key] == group[*key]);
        if let Some(plain) = baseline["groups"].as_array().and_then(|all| all.iter().find(same)) {
            group["name"] = plain["name"].clone();
        }
    }
    entry
}

fn is_name(of: &Value) -> bool {
    of.as_str().is_some_and(|n| (1..=120).contains(&n.len()))
}

/// The map a page wants instead of `now`. A light that joined after the page had read it is an outdated map, not a wrong one.
pub fn check(wanted: &Value, now: &[Value]) -> io::Result<Vec<Place>> {
    let places = read_map(wanted)?;
    let all = wanted.as_array().map_or(&[][..], Vec::as_slice);
    if all.len() != now.len() || all.iter().zip(now).any(|(a, b)| a["id"] != b["id"]) {
        return Err(refused(CHANGED));
    }
    for (light, before) in all.iter().zip(now) {
        if light["name"] != before["name"] || light["led_names"] != before["led_names"] || count(light) != count(before) {
            return Err(refused("the lights' own names and their number cannot be changed"));
        }
        if let Some(turns) = light.get("rotation_quarters") {
            let fine = turns.as_array().is_some_and(|t| t.len() == count(light) && t.iter().all(|q| q.as_u64().is_some_and(|q| q < 4)));
            if !fine {
                return Err(refused("every light is turned by 0 to 3 quarters"));
            }
        }
        let groups = |of: &Value| of["groups"].as_array().cloned().unwrap_or_default();
        let (new, old) = (groups(light), groups(before));
        let same = new.len() == old.len() && new.iter().zip(&old).all(|(a, b)| ["id", "first", "count"].iter().all(|key| a[*key] == b[*key]));
        if !same {
            return Err(refused("the groups of a light cannot be changed"));
        }
        if !new.iter().all(|g| is_name(&g["name"])) {
            return Err(refused("the name of a group has 1 to 120 letters"));
        }
    }
    Ok(places)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn map() -> Vec<Value> {
        let mut map = Vec::new();
        assert!(join(&mut map, "ring", &Plan::govee("H6609", 20)) && join(&mut map, "mouse", &Plan::mouse(8)));
        map
    }

    #[test]
    fn areas_turns_and_names_of_groups_can_be_changed_and_put_back() {
        let now = map();
        let mut wanted = json!(now);
        wanted[0]["regions"][3] = json!([0.1, 0.2, 0.3, 0.4]);
        wanted[0]["groups"][1]["name"] = json!("Above");
        wanted[0]["groups"][1]["enabled"] = json!(false);
        wanted[1]["rotation_quarters"] = json!([0, 1, 2, 3, 0, 0, 0, 0]);
        wanted[1]["enabled"] = json!(false);
        let places = check(&wanted, &now).unwrap();
        assert!(!places[0].is_on(3) && places[0].is_on(0) && !places[1].enabled);
        assert_eq!(standard(&wanted[0], Some(&Plan::govee("H6609", 20))), now[0]);
        assert_eq!(standard(&wanted[1], Some(&Plan::mouse(8))), now[1]);
        assert_eq!(standard(&wanted[1], None), Value::Null);
    }

    #[test]
    fn which_light_is_which_cannot_be_changed() {
        let now = map();
        let change = |change: &dyn Fn(&mut Value)| {
            let mut wanted = json!(now);
            change(&mut wanted);
            check(&wanted, &now).unwrap_err().to_string()
        };
        assert_eq!(change(&|m| m[0]["id"] = json!("other")), CHANGED);
        assert_eq!(change(&|m| drop(m.as_array_mut().unwrap().pop())), CHANGED);
        for wrong in [
            change(&|m| m[0]["name"] = json!("Mine")),
            change(&|m| m[0]["led_names"][0] = json!("Mine")),
            change(&|m| drop(m[1]["regions"].as_array_mut().unwrap().pop())),
            change(&|m| m[1]["regions"][0] = json!([0.5, 0, 0.4, 1])),
            change(&|m| m[0]["groups"][0]["first"] = json!(1)),
            change(&|m| m[0]["groups"][0]["name"] = json!("")),
            change(&|m| m[0]["groups"] = json!([])),
            change(&|m| m[1]["rotation_quarters"] = json!([4, 0, 0, 0, 0, 0, 0, 0])),
            change(&|m| *m = json!({})),
        ] {
            assert_ne!(wrong, CHANGED);
        }
    }

    #[test]
    fn a_light_too_many_stays_out() {
        let mut map = map();
        assert!(!join(&mut map, "wall", &Plan::strip("Wall", MOST_LIGHTS)));
        assert_eq!(map.len(), 2);
    }
}
