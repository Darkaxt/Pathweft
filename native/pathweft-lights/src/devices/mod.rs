//! AMB-19 to AMB-21: one driver per light family, after the controllers of OpenRGB
//! (https://github.com/CalcProgrammer1/OpenRGB, fork Darkaxt/OpenRGB at 3b7f97cd449).
//! A driver only builds and reads messages. How they travel is behind `Hid` and `Datagrams`, so every
//! driver is checked against recorded bytes without a real light.
use effect::{Choice, Effect};
use plan::Plan;
use std::{io, time::Duration};

pub mod corsair;
pub mod effect;
pub mod govee;
pub mod logitech;
pub mod nanoleaf;
pub mod plan;
pub mod qmk_signal;
pub mod spectrum;

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct Rgb(pub u8, pub u8, pub u8);

/// AMB-37, AMB-44: what a light says about itself. Empty when not known.
/// Serial numbers go to the page only, never into the log.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct Info {
    pub maker: String,
    pub model: String,
    pub firmware: String,
    pub serial: String,
    pub connection: String,
}

impl Info {
    pub fn is_empty(&self) -> bool {
        self.maker.is_empty() && self.model.is_empty() && self.firmware.is_empty() && self.serial.is_empty() && self.connection.is_empty()
    }

    pub fn json(&self) -> serde_json::Value {
        serde_json::json!({
            "maker": self.maker,
            "model": self.model,
            "firmware": self.firmware,
            "serial": self.serial,
            "connection": self.connection,
        })
    }
}

/// One opened HID interface. Reports carry their report number in the first byte.
pub trait Hid: Send {
    fn write(&mut self, report: &[u8]) -> io::Result<()>;
    /// The bytes read, 0 when nothing came in time.
    fn read(&mut self, into: &mut [u8], wait: Duration) -> io::Result<usize>;
    fn send_feature(&mut self, report: &[u8]) -> io::Result<()>;
    fn get_feature(&mut self, into: &mut [u8]) -> io::Result<usize>;
    fn info(&self) -> Info {
        Info::default()
    }
}

/// A UDP socket connected to one network light.
pub trait Datagrams: Send {
    fn send(&mut self, data: &[u8]) -> io::Result<()>;
}

/// A light the engine drives. A call may block for as long as its device does, so each light has a
/// thread of its own and never holds up another one.
pub trait Light: Send {
    fn led_count(&self) -> usize;
    /// Its names and places for the light map.
    fn plan(&self) -> Plan {
        Plan::strip("Light", self.led_count())
    }
    /// Maker, model, firmware, serial number and connection, when known.
    fn info(&self) -> Info {
        Info::default()
    }
    /// Takes the light over from its own effect.
    fn start(&mut self) -> io::Result<()>;
    fn show(&mut self, colours: &[Rgb]) -> io::Result<()>;
    /// Called when `KEEPALIVE` has passed; `colours` are the ones shown last.
    fn keep_alive(&mut self, colours: &[Rgb]) -> io::Result<()>;
    /// Whether `keep_alive` is due by the clock alone, also while colours keep changing.
    fn keep_alive_always(&self) -> bool {
        false
    }
    /// Called often between pictures, for a light that speaks on its own (left alone, moved again, switched on).
    fn listen(&mut self) -> io::Result<()> {
        Ok(())
    }
    /// Called when USB devices came or went. An error: the light has to be looked for again.
    fn devices_changed(&mut self) -> io::Result<()> {
        Ok(())
    }
    /// Gives the light its own effect back.
    fn release(&mut self) -> io::Result<()>;
    /// The effects it has in itself. Asked for only while it does not follow the screen.
    fn effects(&mut self) -> io::Result<Vec<Effect>> {
        Ok(Vec::new())
    }
    /// Shows one of `effects`. A light with `holds` shows it until `release`; the others keep it by themselves.
    fn play(&mut self, _: &Choice) -> io::Result<()> {
        Err(io::ErrorKind::Unsupported.into())
    }
    fn holds(&self) -> bool {
        false
    }
}

pub const KEEPALIVE: Duration = Duration::from_secs(30);

fn wrong_count(got: usize, want: usize) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidInput, format!("{got} colours for {want} lights"))
}

#[cfg(test)]
mod reference_tests;

#[cfg(test)]
pub(crate) mod fake {
    use super::*;
    use std::{
        collections::VecDeque,
        sync::{Arc, Mutex},
    };

    #[derive(Default)]
    pub struct Log {
        pub written: Vec<Vec<u8>>,
        pub features: Vec<Vec<u8>>,
        pub reads: VecDeque<Vec<u8>>,
        pub feature_reads: VecDeque<Vec<u8>>,
        pub fail_writes: usize,
    }

    /// A device that notes what it is sent and answers what the test laid out.
    #[derive(Clone, Default)]
    pub struct Fake(pub Arc<Mutex<Log>>);

    fn take(from: &mut VecDeque<Vec<u8>>, into: &mut [u8]) -> usize {
        let Some(next) = from.pop_front() else { return 0 };
        let n = next.len().min(into.len());
        into[..n].copy_from_slice(&next[..n]);
        n
    }

    impl Fake {
        fn note(&self, data: &[u8]) -> io::Result<()> {
            let mut log = self.0.lock().unwrap();
            if log.fail_writes > 0 {
                log.fail_writes -= 1;
                return Err(io::ErrorKind::BrokenPipe.into());
            }
            log.written.push(data.to_vec());
            Ok(())
        }
        pub fn drain(&self) -> Vec<Vec<u8>> {
            std::mem::take(&mut self.0.lock().unwrap().written)
        }
    }

    impl Hid for Fake {
        fn write(&mut self, report: &[u8]) -> io::Result<()> {
            self.note(report)
        }
        fn read(&mut self, into: &mut [u8], _: Duration) -> io::Result<usize> {
            Ok(take(&mut self.0.lock().unwrap().reads, into))
        }
        fn send_feature(&mut self, report: &[u8]) -> io::Result<()> {
            self.0.lock().unwrap().features.push(report.to_vec());
            Ok(())
        }
        fn get_feature(&mut self, into: &mut [u8]) -> io::Result<usize> {
            Ok(take(&mut self.0.lock().unwrap().feature_reads, into))
        }
    }

    impl Datagrams for Fake {
        fn send(&mut self, data: &[u8]) -> io::Result<()> {
            self.note(data)
        }
    }
}
