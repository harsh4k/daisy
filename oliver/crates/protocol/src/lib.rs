pub mod v1 {
    tonic::include_proto!("oliver.v1");
}

mod permit;

pub use permit::{PermitError, PermitWindow, StartContext};
